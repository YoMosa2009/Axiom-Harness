using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace Malx_AI.Agent
{
    /// <summary>
    /// The Windows counterpart of the Linux and macOS sandbox. A command runs with Windows' "low" integrity level, so
    /// Windows itself refuses every change outside the folders marked for it: the project, its temporary folder and a
    /// package cache. It can still read what the person can read; the text check before it asks about that.
    /// Code that a model wrote for Chat runs with a restricted token as well, which cannot read the person's files.
    /// The app starts itself with <see cref="Argument"/>, and that copy starts the command: .NET cannot start a program
    /// with another token, and this way output, exit code and stopping work as for any other command.
    /// </summary>
    internal static class WindowsBox
    {
        public const string Argument = "--axiom-box";

        /// <summary>The program to start as the helper. The app sets it at its start; without it nothing is locked in.</summary>
        internal static string? Helper { get; set; }

        /// <summary>The app's data folder: package caches go there, and it is never marked as a project.</summary>
        internal static string Data { get; set; } = string.Empty;

        /// <summary>Made up for this purpose and held by nobody: folders that Chat's code may use name it.</summary>
        internal const string CodeSid = "S-1-5-21-2718093621-1640531527-3141592653-1019";

        /// <summary>The same for the "app container" that Chat's code runs in, as browser tabs and Store apps do.</summary>
        internal const string AppSid = "S-1-15-2-2718093621-1640531527-3141592653-1019202611-577215664-1414213562-1732050807";

        // Commands that Windows refused something inside the box, with what the question then says. Sent again, they are put to the person.
        private static readonly ConcurrentDictionary<string, string> Refused = new(StringComparer.Ordinal);

        private const string RefusedWhy = "the command itself: locked into the project it was refused something, so it would run without the lock";

        // Git Bash and shell hooks run on MSYS. Its programs share memory by name, and Windows refuses a locked-in one that
        // memory when a normal one made it first. Letting it in would let locked-in code reach the person's own shells.
        private static readonly Regex NoGitShell = new(@"\*\*\* fatal error - .{0,300}?(?:0xC0000022|Win32 error 5\b)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal const string GitShellWhy = "the command itself: Git's shell (Git Bash and shell hooks) could not start inside the lock, "
            + "because Windows keeps it apart from a Git Bash or Git shell that is already open. It would run without the lock and could change anything your account can";

        internal const string GitShellHint = "\n[Git's shell (Git Bash and shell hooks) could not start inside the lock while another one is open on this computer. "
            + "If this has to run, send exactly the same command again: the user is then asked. Otherwise do without it.]";

        private static readonly Regex RefusedText = new(
            @"access(?: to .{1,400}?)? is denied|access denied|permission denied|operation not permitted|\bE(?:PERM|ACCES)\b|WinError 5\b|0xC0000022|UnauthorizedAccess|requested registry access is not allowed",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant);

        internal const string Hint = "\n[This command ran locked into the project folder, and Windows refused it something outside. "
            + "If it really has to change something there, send exactly the same command again: the user is then asked. Otherwise do it another way.]";

        /// <summary>What to add to a command's output when the box stopped it, or nothing. Remembers the command.</summary>
        internal static string HintFor(string command, AgentScope? scope, string output)
        {
            // PowerShell breaks its messages into lines anywhere.
            string flat = Regex.Replace(output, @"\s+", " ");
            if (!OperatingSystem.IsWindows() || scope == null || !RefusedText.IsMatch(flat))
                return string.Empty;
            if (NoGitShell.IsMatch(flat))
            {
                Refused[Key(command, scope.RootPath)] = GitShellWhy;
                return GitShellHint;
            }
            // Windows keeps the old permissions of a file that was moved here, so it may lack the mark.
            string root = WindowsMark.Real(scope.RootPath);
            if (Regex.Matches(output, @"'([^'\r\n]{1,260})'|""([^""\r\n]{1,260})""|([^\s'""]{1,260})").Select(m => m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value.TrimEnd(':', '.', ',')).Distinct().Take(200)
                .Any(name => InProject(name, root) is { } file && !WindowsMark.IsMarked(file)))
            {
                WindowsMark.Refresh(root);
                return "\n[Some files in the project were not prepared for commands yet. They are now: send the same command again.]";
            }
            Refused[Key(command, scope.RootPath)] = RefusedWhy;
            return Hint;
        }

        private static string? InProject(string name, string root)
        {
            try
            {
                string full = Path.GetFullPath(name, root);
                return full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) && Path.Exists(full) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>Marks a project ahead of its first command: with very many files that takes a while.</summary>
        public static void Warm(AgentScope scope)
        {
            if (OperatingSystem.IsWindows() && Helper != null && !scope.EntireComputer && Directory.Exists(scope.RootPath))
                _ = System.Threading.Tasks.Task.Run(() => Mark(WindowsMark.Real(scope.RootPath), out _));
        }

        [SupportedOSPlatform("windows")]
        private static string? Mark(string root, out string cache)
        {
            cache = Path.Combine(Data, "CommandCache", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16]);
            Directory.CreateDirectory(cache);
            return WindowsMark.Open(root, unfinished: cache + ".unfinished");
        }

        /// <summary>Whether commands in this project will run unlocked, as far as that shows before the folder is marked.</summary>
        [SupportedOSPlatform("windows")]
        public static bool CannotLock(string root)
        {
            try { return WindowsMark.WhyNever(WindowsMark.Real(root)) != null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
        }

        // Folders whose commands cannot be locked in: true when the person said yes to that, until the app closes, and false
        // when the lock failed there without warning.
        private static readonly ConcurrentDictionary<string, bool> Unlocked = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The question to put before a command that would run without the lock, or null when there is none.</summary>
        internal static string? UnlockedQuestion(AgentScope scope)
        {
            if (!OperatingSystem.IsWindows() || Helper == null || scope.EntireComputer || string.IsNullOrWhiteSpace(scope.RootPath))
                return null;
            if (Unlocked.TryGetValue(FolderKey(scope.RootPath), out bool allowed) ? allowed : !CannotLock(scope.RootPath))
                return null;
            return $"Windows can't lock commands into this folder ({scope.RootPath}). They run with your user account's full rights, "
                + "so a script could also change files outside it.\nYour yes counts for this folder until Yardcat closes.";
        }

        /// <summary>The person said yes to commands without the lock in this folder.</summary>
        internal static void AllowUnlocked(string root) => Unlocked[FolderKey(root)] = true;

        internal static void ForgetUnlocked() => Unlocked.Clear();

        /// <summary>Whether a command may run although the lock failed. If not, the next one is asked about.</summary>
        internal static bool MayRunUnlocked(string root) => Unlocked.GetOrAdd(FolderKey(root), false);

        private static string FolderKey(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

        /// <summary>What to ask with when this command was refused something in the box before, or null.</summary>
        internal static string? WhyRefused(string command, string root) => Refused.GetValueOrDefault(Key(command, root));

        private static string Key(string command, string? root) => Path.TrimEndingDirectorySeparator(root ?? string.Empty).ToUpperInvariant() + "\n" + command.Trim();

        /// <summary>
        /// Locks a prepared command into the project, or returns null when it runs as before: whole-computer access, a
        /// command the person allowed to leave the project, or a folder that cannot be marked (<paramref name="why"/>).
        /// </summary>
        [SupportedOSPlatform("windows")]
        public static PosixRun? ForProject(ProcessStartInfo start, AgentScope? scope, OutsideCommand? approved, out string? why)
        {
            why = null;
            if (Helper == null || scope == null || scope.EntireComputer || approved != null)
                return null;
            string root = WindowsMark.Real(scope.RootPath);
            why = Mark(root, out string cache) ?? WindowsMark.Open(cache, own: true) ?? (scope.Temp is { } temp ? WindowsMark.Open(temp, own: true) : null);
            if (why != null)
                return null;
            Redirect(start, cache, root);
            return new Run(Locked(start, "project " + Environment.ProcessId), root);
        }

        /// <summary>A program that runs code a model wrote for Chat. It may use <paramref name="folder"/> and read <paramref name="programs"/>.</summary>
        [SupportedOSPlatform("windows")]
        public static PosixRun ForCode(ProcessStartInfo start, string folder, params string[] programs)
        {
            if (Helper == null)
                throw new InvalidOperationException("Code cannot run: Yardcat could not lock it in.");
            if (WindowsMark.Open(folder, own: true) is { } why)
                throw new InvalidOperationException("Code cannot run: " + why);
            // A program that only an administrator could open to the container (Java in Program Files) runs with a restricted
            // token: it cannot read the person's profile or change anything outside, but it reads what every user of this PC may.
            string kind = programs.All(WindowsMark.AllowProgram) ? "code" : "code-for-users";
            WindowsMark.Allow(folder, kind == "code" ? AppSid : CodeSid);
            // The run gets only what programs need to start; the app's own environment can hold keys.
            var keep = start.Environment.Where(pair => CodeVariables.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)).ToList();
            start.Environment.Clear();
            foreach ((string name, string? value) in keep)
                start.Environment[name] = value;
            foreach (string name in new[] { "TEMP", "TMP", "USERPROFILE", "APPDATA", "LOCALAPPDATA" })
                start.Environment[name] = folder;
            return new Run(Locked(start, kind + " " + Environment.ProcessId), null);
        }

        private static readonly string[] CodeVariables = ["PATH", "SystemRoot", "windir", "SystemDrive", "ComSpec", "PATHEXT", "LANG", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE"];

        private static ProcessStartInfo Locked(ProcessStartInfo start, string kind)
        {
            string line = Quote(start.FileName) + " " + (start.ArgumentList.Count > 0 ? string.Join(' ', start.ArgumentList.Select(Quote)) : start.Arguments);
            start.FileName = Helper!;
            start.ArgumentList.Clear();
            start.Arguments = $"{Argument} {kind} -- {line}";
            start.RedirectStandardInput = true;
            return start;
        }

        /// <summary>One argument as programs built with Microsoft's C runtime read it back.</summary>
        internal static string Quote(string argument)
        {
            if (argument.Length > 0 && argument.All(c => !char.IsWhiteSpace(c) && c != '"'))
                return argument;
            string text = Regex.Replace(argument, @"(\\*)""", "$1$1\\\"");
            return "\"" + Regex.Replace(text, @"(\\+)\z", "$1$1") + "\"";
        }

        /// <summary>Points package caches at a folder the command may write; what the person already has is read from where it is.</summary>
        private static void Redirect(ProcessStartInfo start, string cache, string root)
        {
            var environment = start.Environment;
            string packages = environment.TryGetValue("NUGET_PACKAGES", out string? set) && !string.IsNullOrWhiteSpace(set) ? set
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            if (Directory.Exists(packages))
                environment["NUGET_FALLBACK_PACKAGES"] = packages;
            foreach ((string name, string folder) in new[]
            {
                ("NUGET_PACKAGES", "nuget"), ("NUGET_HTTP_CACHE_PATH", "nuget-http"), ("DOTNET_CLI_HOME", "dotnet"), ("npm_config_cache", "npm"), ("npm_config_store_dir", "pnpm"),
                ("YARN_CACHE_FOLDER", "yarn"), ("PIP_CACHE_DIR", "pip"), ("UV_CACHE_DIR", "uv"), ("CARGO_HOME", "cargo"), ("GOMODCACHE", "go-mod"), ("GOCACHE", "go-build"),
                ("GRADLE_USER_HOME", "gradle"), ("MPLCONFIGDIR", "matplotlib")
            })
                environment[name] = Path.Combine(cache, folder);
            environment["PSModuleAnalysisCachePath"] = Path.Combine(cache, "ps-modules");
            environment["MAVEN_ARGS"] = $"-Dmaven.repo.local={Path.Combine(cache, "maven")}";
            // A build server started here would stay locked in and serve later builds, or one from outside could not be used.
            environment["MSBUILDDISABLENODEREUSE"] = "1";
            environment["UseSharedCompilation"] = "false";
            environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            environment["DOTNET_NOLOGO"] = "1";
            environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
            environment["GIT_TERMINAL_PROMPT"] = "0";
        }

        [SupportedOSPlatform("windows")]
        private sealed class Run : PosixRun
        {
            private string? _root;

            public Run(ProcessStartInfo start, string? root) : base(start)
            {
                _root = root;
                if (root != null)
                    WindowsMark.Begin(root);
            }

            public override void Kill(Process process) => ProcessTree.Kill(process);

            public override void Dispose()
            {
                if (System.Threading.Interlocked.Exchange(ref _root, null) is { } root)
                    WindowsMark.End(root);
            }
        }

        /// <summary>The helper: "--axiom-box KIND APP -- command line", with the process id of the app and the kind "project", "code" or "code-for-users". Returns the command's exit code.</summary>
        [SupportedOSPlatform("windows")]
        public static int RunHelper(string[] args)
        {
            try
            {
                string all = Environment.CommandLine;
                int from = all.IndexOf(" -- ", all.IndexOf(Argument, StringComparison.Ordinal) + 1, StringComparison.Ordinal);
                if (args.Length < 5 || args[0] != Argument || args[1] is not ("project" or "code" or "code-for-users") || from < 0)
                    throw new InvalidOperationException("bad arguments");
                return BoxedProcess.Run(all[(from + 4)..], int.Parse(args[2], CultureInfo.InvariantCulture), code: args[1] != "project", container: args[1] == "code");
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or FormatException)
            {
                using Stream error = Console.OpenStandardError();
                error.Write(Encoding.UTF8.GetBytes("Yardcat: the command did not run: " + ex.Message + Environment.NewLine));
                return 126;
            }
        }
    }

    /// <summary>Starts one program with a lowered token and waits for it.</summary>
    [SupportedOSPlatform("windows")]
    internal static class BoxedProcess
    {
        private const string LowLevel = "S-1-16-4096";

        /// <param name="runsFor">The app. When it ends, however that happens, the program ends too.</param>
        /// <param name="code">Chat's code, and not a command in a project.</param>
        public static int Run(string commandLine, int runsFor, bool code, bool container)
        {
            nint app = OpenProcess(0x100000, false, runsFor);
            Check(app != 0);
            Check(OpenProcessToken(-1, 0xF01FF, out nint own));
            nint token;
            string self = container ? WindowsBox.AppSid : WindowsBox.CodeSid;
            if (container)
            {
                // Windows opens only its own folders and what names this container: neither the person's files nor other drives.
                nint package = Sid(WindowsBox.AppSid);
                SidAndAttributes[] network = [new() { Sid = Sid("S-1-15-3-1"), Attributes = 4 }, new() { Sid = Sid("S-1-15-3-3"), Attributes = 4 }];
                var none = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>() };
                int status = NtCreateLowBoxToken(out token, own, 0xF01FF, ref none, package, network.Length, network, 0, 0);
                if (status != 0)
                    throw new Win32Exception(RtlNtStatusToDosError(status));
            }
            else if (code)
            {
                // Both the person and one of these must be allowed: the code's own folder, or what every user may read.
                nint[] sids = [Sid(WindowsBox.CodeSid), Sid("S-1-1-0"), Sid("S-1-5-12"), Sid("S-1-5-32-545")];
                Check(CreateRestrictedToken(own, 1, 0, 0, 0, 0, sids.Length, sids.Select(sid => new SidAndAttributes { Sid = sid }).ToArray(), out token));
            }
            else
                Check(DuplicateTokenEx(own, 0xF01FF, 0, 2, 1, out token));
            if (code)
            {
                // What the program makes for itself must be open to itself.
                var list = new RawSecurityDescriptor($"D:(A;;GA;;;{WindowsIdentity.GetCurrent().User})(A;;GA;;;SY)(A;;GA;;;{self})").DiscretionaryAcl!;
                byte[] bytes = new byte[list.BinaryLength];
                list.GetBinaryForm(bytes, 0);
                nint standard = Copy(bytes);
                Check(SetTokenInformation(token, 6, ref standard, nint.Size));
            }
            if (!container)
            {
                var level = new SidAndAttributes { Sid = Sid(LowLevel), Attributes = 0x20 };
                Check(SetTokenInformation(token, 25, ref level, Marshal.SizeOf<SidAndAttributes>()));
            }

            var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Flags = 0x100, Input = GetStdHandle(-10), Output = GetStdHandle(-11), Error = GetStdHandle(-12) };
            foreach (nint handle in new[] { start.Input, start.Output, start.Error })
                SetHandleInformation(handle, 1, 1);
            const uint suspended = 4, noWindow = 0x08000000;
            Check(CreateProcessAsUserW(token, null, new StringBuilder(commandLine), 0, 0, true, suspended | noWindow, 0, null, ref start, out ProcessInformation made));
            if (code)
            {
                // Nothing it starts outlives it, and it reaches no other program's windows, clipboard or the session.
                nint job = CreateJobObjectW(0, null);
                var limits = new ExtendedLimits { LimitFlags = 0x2000 | 0x8, ActiveProcessLimit = 32 };
                int nothing = 0xFF;
                if (job == 0 || !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()) || !SetInformationJobObject(job, 4, ref nothing, 4)
                    || !AssignProcessToJobObject(job, made.Process))
                {
                    int error = Marshal.GetLastWin32Error();
                    TerminateProcess(made.Process, 126);
                    throw new Win32Exception(error);
                }
            }
            ResumeThread(made.Thread);
            // Only the program itself holds the pipes now, so whoever reads them sees their end when it ends.
            foreach (nint handle in new[] { start.Input, start.Output, start.Error }.Distinct())
                CloseHandle(handle);
            WaitForMultipleObjects(2, [made.Process, app], false, -1);
            if (WaitForSingleObject(made.Process, 0) != 0)
            {
                if (!code) // For code this process holds a job, and everything ends with it.
                    EndTree(made.ProcessId);
                return 126;
            }
            GetExitCodeProcess(made.Process, out uint exit);
            return unchecked((int)exit);
        }

        private static void EndTree(int id)
        {
            try
            {
                using Process command = Process.GetProcessById(id);
                command.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or AggregateException) { } // It ended meanwhile.
        }

        private static nint Sid(string text)
        {
            var sid = new SecurityIdentifier(text);
            byte[] bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            return Copy(bytes);
        }

        // Never freed: this process ends with the command.
        private static nint Copy(byte[] bytes)
        {
            nint memory = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, memory, bytes.Length);
            return memory;
        }

        private static void Check(bool worked)
        {
            if (!worked)
                throw new Win32Exception();
        }

        [StructLayout(LayoutKind.Sequential)] private struct SidAndAttributes { public nint Sid; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public nint Process, Thread; public int ProcessId, ThreadId; }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public int Size; public nint Reserved, Desktop, Title; public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
            public short Show, Reserved2; public nint Reserved3, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public long ProcessTime, JobTime; public uint LimitFlags; public nuint MinimumSet, MaximumSet; public uint ActiveProcessLimit; public nuint Affinity; public uint Priority, Scheduling;
            public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }

        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(nint token, uint access, nint attributes, int level, int type, out nint copy);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CreateRestrictedToken(nint token, uint flags, int off, nint offSids, int privileges, nint offPrivileges, int count, SidAndAttributes[] sids, out nint made);
        [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes { public int Length; public nint Root, Name; public uint Attributes; public nint Security, Quality; }
        [DllImport("ntdll.dll")] private static extern int NtCreateLowBoxToken(out nint token, nint from, uint access, ref ObjectAttributes attributes, nint container, int count, SidAndAttributes[] capabilities, int handles, nint list);
        [DllImport("ntdll.dll")] private static extern int RtlNtStatusToDosError(int status);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(nint token, int kind, ref nint value, int length);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(nint token, int kind, ref SidAndAttributes value, int length);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CreateProcessAsUserW(nint token, string? program, StringBuilder line, nint a, nint b, bool inherit, uint flags, nint environment, string? folder, ref StartupInfo start, out ProcessInformation made);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GetStdHandle(int which);
        [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(nint handle, int mask, int flags);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")] private static extern int WaitForMultipleObjects(int count, nint[] handles, bool all, int milliseconds);
        [DllImport("kernel32.dll")] private static extern int WaitForSingleObject(nint handle, int milliseconds);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint process, out uint code);
        [DllImport("kernel32.dll")] private static extern int ResumeThread(nint thread);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(nint process, uint code);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateJobObjectW(nint attributes, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref ExtendedLimits limits, int length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref int limits, int length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    }
}
