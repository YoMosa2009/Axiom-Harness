using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI
{
    internal static class JavaExecutionService
    {
        private const int MaximumCodeCharacters = 200_000;
        private const int MaximumOutputCharacters = 120_000;
        private static readonly Regex PublicClassRegex = new(
            @"\bpublic\s+(?:final\s+)?class\s+(?<name>[A-Za-z_$][\w$]*)",
            RegexOptions.Compiled);
        private static readonly Regex AnyClassRegex = new(
            @"\bclass\s+(?<name>[A-Za-z_$][\w$]*)",
            RegexOptions.Compiled);
        private static readonly Regex FencedJavaRegex = new(
            @"```(?:java)\s*\r?\n(?<code>[\s\S]*?)```",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Linux and macOS: puts a run into the sandbox, or throws with the reason why that is not possible.</summary>
        internal static Func<string, string[], string, Agent.PosixRun>? Confine { get; set; }

        internal static bool TryExtractExplicitCode(string text, out string code)
        {
            Match match = FencedJavaRegex.Match(text ?? string.Empty);
            code = match.Success ? match.Groups["code"].Value.Trim() : string.Empty;
            return code.Length > 0;
        }

        internal static async Task<string> ExecuteAsync(
            string code,
            CancellationToken token,
            TimeSpan? timeout = null,
            string? jdk = null)
        {
            string source = (code ?? string.Empty).Trim();
            if (source.Length == 0)
                return "Java tool received no source code.";
            if (source.Length > MaximumCodeCharacters)
                return $"Java source exceeds the {MaximumCodeCharacters:N0}-character safety limit.";
            if (Regex.IsMatch(source, @"(?m)^\s*package\s+"))
                return "Java packages are not supported by the temporary single-file runner. Use a package-free class with main(String[] args).";

            string? javac, java;
            if (OperatingSystem.IsWindows())
            {
                (string? home, string? why) = await Task.Run(() => ChooseJdk(jdk != null ? [jdk] : InstalledJdks(), Agent.WindowsMark.AllowProgram), token);
                if (home == null)
                    return why!;
                javac = Path.Combine(home, "bin", "javac.exe");
                java = Path.Combine(home, "bin", "java.exe");
            }
            else
            {
                javac = FindExecutable("javac");
                java = FindExecutable("java");
                if (javac == null || java == null)
                    return "Java execution is unavailable because a JDK (javac and java) was not found on PATH.";
            }

            Match classMatch = PublicClassRegex.Match(source);
            if (!classMatch.Success)
                classMatch = AnyClassRegex.Match(source);
            string className = classMatch.Success ? classMatch.Groups["name"].Value : "Main";

            // On Linux and macOS the temporary folder can be shared by every user, so the folder is private and new.
            string workingDirectory = OperatingSystem.IsWindows()
                ? Path.Combine(Path.GetTempPath(), "Axiom", "JavaSandbox", Guid.NewGuid().ToString("N"))
                : Directory.CreateTempSubdirectory("axiom-java-").FullName;
            Directory.CreateDirectory(workingDirectory);
            CodeFolders.CleanOnce();
            string sourcePath = Path.Combine(workingDirectory, className + ".java");

            try
            {
                await File.WriteAllTextAsync(sourcePath, source, new UTF8Encoding(false), token);
                TimeSpan executionTimeout = timeout ?? TimeSpan.FromSeconds(15);

                ProcessResult compile = await RunProcessAsync(
                    javac,
                    [sourcePath],
                    workingDirectory,
                    executionTimeout,
                    token);
                if (compile.TimedOut)
                    return "Java compilation timed out.";
                if (compile.ExitCode != 0)
                    return "Java compilation failed:\n" + BoundOutput(compile.CombinedOutput);

                ProcessResult run = await RunProcessAsync(
                    java,
                    ["-cp", workingDirectory, className],
                    workingDirectory,
                    executionTimeout,
                    token);
                if (run.TimedOut)
                    return "Java execution timed out.";

                string output = BoundOutput(run.CombinedOutput);
                if (run.ExitCode != 0)
                    return $"Java exited with code {run.ExitCode}:\n{output}";
                return string.IsNullOrWhiteSpace(output)
                    ? "Java completed successfully with no output."
                    : output;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return "Java execution failed: " + ex.Message;
            }
            finally
            {
                await PythonSession.DeleteAsync(workingDirectory);
            }
        }

        internal const string NoJdk = "Java execution is unavailable because no JDK was found. Install one (for example Eclipse Temurin or Microsoft Build of OpenJDK) into Program Files, or set JAVA_HOME to it.";

        /// <summary>
        /// The first JDK that the locked-in run may read. Without that the run would have to be locked less tightly and
        /// could read other drives, so there is no Java then.
        /// </summary>
        internal static (string? Home, string? Why) ChooseJdk(IEnumerable<string> homes, Func<string, bool> mayRead)
        {
            string? closed = null;
            foreach (string home in homes)
            {
                if (mayRead(home))
                    return (home, null);
                closed ??= home;
            }
            return (null, closed == null ? NoJdk
                : $"Java cannot run here: the locked-in run may not read {closed}, and only an administrator could allow that. Install a JDK into Program Files with its normal installer, then try again.");
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static IEnumerable<string> InstalledJdks()
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
            return JdkHomes(
                [Environment.GetEnvironmentVariable("JAVA_HOME"), Environment.GetEnvironmentVariable("JDK_HOME")],
                (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries),
                [programs, own],
                Agent.WindowsMark.Real);
        }

        private static readonly string[] JdkVendors = ["Java", "Eclipse Adoptium", "Eclipse Foundation", "Microsoft", "Zulu", "Amazon Corretto", "BellSoft", "Semeru"];

        /// <summary>
        /// The JDK folders on this computer: what the person named, then what is on PATH, then the usual install folders,
        /// newest first. A folder counts only with a compiler, a launcher and the JDK's "release" file.
        /// </summary>
        internal static IEnumerable<string> JdkHomes(IEnumerable<string?> named, IEnumerable<string> pathFolders, IEnumerable<string> programFolders, Func<string, string> real)
        {
            static int Version(string folder) => Regex.Match(Path.GetFileName(folder), @"\d+") is { Success: true } match && int.TryParse(match.Value, out int version) ? version : 0;
            static IEnumerable<string> Folders(string parent)
            {
                try { return Directory.Exists(parent) ? Directory.GetDirectories(parent) : []; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
            }

            // PATH often holds a link to the launcher in another folder, so the link is followed first.
            IEnumerable<string?> onPath = pathFolders.Select(folder => folder.Trim().Trim('"'))
                .Where(folder => folder.Length > 0 && File.Exists(Path.Combine(folder, "javac.exe")))
                .Select(folder => Path.GetDirectoryName(Path.GetDirectoryName(real(Path.Combine(folder, "javac.exe")))));
            IEnumerable<string?> installed = programFolders.SelectMany(root => JdkVendors.SelectMany(vendor => Folders(Path.Combine(root, vendor))))
                .OrderByDescending(Version);
            return named.Concat(onPath).Concat(installed)
                .Where(home => !string.IsNullOrWhiteSpace(home) && Path.IsPathFullyQualified(home.Trim().Trim('"')))
                .Select(home => Path.TrimEndingDirectorySeparator(real(home!.Trim().Trim('"'))))
                .Where(home => File.Exists(Path.Combine(home, "release")) && File.Exists(Path.Combine(home, "bin", "javac.exe")) && File.Exists(Path.Combine(home, "bin", "java.exe")))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static string? FindExecutable(string name)
        {
            // /usr/bin/java and javac on a Mac are stand-ins that only ask for a JDK to be installed.
            if (OperatingSystem.IsMacOS())
                return FindOnMac(name);

            foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                         .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(directory.Trim().Trim('"'), name);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch
                {
                }
            }

            return null;
        }

        private static string? FindOnMac(string name)
        {
            var folders = new List<string>();
            try
            {
                using Process? javaHome = Process.Start(new ProcessStartInfo("/usr/libexec/java_home")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                if (javaHome != null)
                {
                    javaHome.BeginErrorReadLine();
                    string home = javaHome.StandardOutput.ReadToEnd().Trim();
                    if (javaHome.WaitForExit(5000) && javaHome.ExitCode == 0 && home.Length > 0)
                        folders.Add(home + "/bin");
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
            folders.Add("/opt/homebrew/opt/openjdk/bin");
            folders.Add("/usr/local/opt/openjdk/bin");
            folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                .Split(':', StringSplitOptions.RemoveEmptyEntries)
                .Where(folder => folder.StartsWith('/') && folder.TrimEnd('/') != "/usr/bin"));
            return folders.Select(folder => folder.TrimEnd('/') + "/" + name).FirstOrDefault(File.Exists);
        }

        private static async Task<ProcessResult> RunProcessAsync(
            string executable,
            string[] arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken token)
        {
            using Agent.PosixRun confined = await Task.Run(() => OperatingSystem.IsWindows() ? OnWindows(executable, arguments, workingDirectory)
                : (Confine ?? throw new InvalidOperationException("there is no sandbox for it."))(executable, arguments, workingDirectory), token);
            var startInfo = confined.StartInfo;

            using var process = new Process { StartInfo = startInfo };
            process.Start();
            process.StandardInput.Close();
            Task<string> stdout = ReadStartAsync(process.StandardOutput, token);
            Task<string> stderr = ReadStartAsync(process.StandardError, token);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
                string output = await stdout;
                string error = await stderr;
                return new ProcessResult(process.ExitCode, false, Combine(output, error));
            }
            catch (OperationCanceledException)
            {
                confined.Kill(process);
                token.ThrowIfCancellationRequested();
                return new ProcessResult(-1, true, string.Empty);
            }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static Agent.PosixRun OnWindows(string executable, string[] arguments, string folder)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            // The code may read this folder, so it must be a JDK and not, say, the person's own folder with a bin in it.
            string jdk = Path.GetDirectoryName(Path.GetDirectoryName(Agent.WindowsMark.Real(executable)))!;
            if (!File.Exists(Path.Combine(jdk, "release")))
                throw new InvalidOperationException($"{executable} does not belong to a normal JDK folder.");
            // Everything the JDK keeps for itself goes to the run's folder, and it takes a bounded share of the memory.
            string vm = Path.GetFileNameWithoutExtension(executable) == "javac" ? "-J" : string.Empty;
            foreach (string argument in (string[])[vm + "-Djava.io.tmpdir=" + folder, vm + "-XX:-UsePerfData", vm + "-Xmx512m", .. arguments])
                start.ArgumentList.Add(argument);
            return Agent.WindowsBox.ForCode(start, folder, jdk);
        }

        /// <summary>The first part of a stream. The rest is read and dropped, so that a chatty program cannot fill the memory.</summary>
        internal static async Task<string> ReadStartAsync(TextReader reader, CancellationToken token)
        {
            var kept = new StringBuilder();
            var buffer = new char[8192];
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
                kept.Append(buffer, 0, Math.Min(read, Math.Max(0, MaximumOutputCharacters + 1 - kept.Length)));
            return kept.ToString();
        }

        private static string Combine(string stdout, string stderr)
        {
            var builder = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(stdout))
                builder.AppendLine(stdout.TrimEnd());
            if (!string.IsNullOrWhiteSpace(stderr))
            {
                if (builder.Length > 0)
                    builder.AppendLine();
                builder.AppendLine("stderr:");
                builder.Append(stderr.TrimEnd());
            }
            return builder.ToString().Trim();
        }

        private static string BoundOutput(string value)
        {
            string normalized = value ?? string.Empty;
            return normalized.Length <= MaximumOutputCharacters
                ? normalized
                : normalized[..MaximumOutputCharacters] + "\n[output truncated]";
        }

        private readonly record struct ProcessResult(int ExitCode, bool TimedOut, string CombinedOutput);
    }
}
