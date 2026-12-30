using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Malx_AI.Agent
{
    /// <summary>
    /// A temporary folder of its own for each project an agent works in. Commands find it under TEMP, TMP and TMPDIR and
    /// it counts as part of the project; the computer's shared one does not. It goes when the app closes, and what a
    /// crash left behind goes at the next start.
    /// </summary>
    internal static class AgentTempFolder
    {
        private static readonly Regex Made = new(@"\Aaxiom-agent-(\d{1,10})-[0-9a-f]{16}\z", RegexOptions.Compiled);
        private static readonly Dictionary<string, string?> Folders = new(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

        /// <summary>Off Windows always /tmp: a Mac's own one is so long that programs could not make their sockets below it.</summary>
        private static string Shared => OperatingSystem.IsWindows() ? Path.GetTempPath() : OperatingSystem.IsMacOS() ? "/private/tmp/" : "/tmp/";

        /// <summary>The folder for a project, made on first use. Null when there can be none, or the project holds the shared one anyway.</summary>
        public static string? For(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                return null;
            lock (Folders)
            {
                try
                {
                    string project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), shared = Shared;
                    // Someone may have deleted it while the app runs.
                    if (Folders.TryGetValue(project, out string? known) && (known == null || Directory.Exists(known)))
                        return known;
                    if (Folders.Count == 0)
                    {
                        AppDomain.CurrentDomain.ProcessExit += (_, _) => DeleteOwn();
                        _ = Task.Run(() => Sweep(shared));
                    }
                    StringComparison compare = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                    bool holdsIt = Path.EndsInDirectorySeparator(project) ? shared.StartsWith(project, compare) : (shared.TrimEnd('/', '\\') + Path.DirectorySeparatorChar).StartsWith(project + Path.DirectorySeparatorChar, compare);
                    return Folders[project] = holdsIt ? null : Make(shared);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    return null;
                }
            }
        }

        private static string Make(string shared)
        {
            string path = Path.Combine(shared, $"axiom-agent-{Environment.ProcessId}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}");
            if (OperatingSystem.IsWindows())
                return Directory.CreateDirectory(path).FullName;
            // Others on this computer may not look into it.
            const UnixFileMode mine = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            path = Directory.CreateDirectory(path, mine).FullName;
            if (File.GetUnixFileMode(path) != mine || new DirectoryInfo(path).LinkTarget != null)
                throw new IOException("the temporary folder is not this app's own");
            return path;
        }

        /// <summary>Points a command's temporary files there.</summary>
        public static void Use(ProcessStartInfo start, AgentScope? scope)
        {
            if (scope?.Temp is not { } folder)
                return;
            foreach (string name in new[] { "TEMP", "TMP", "TMPDIR" })
                start.Environment[name] = folder;
        }

        private static void DeleteOwn()
        {
            lock (Folders)
            {
                foreach (string folder in Folders.Values.OfType<string>())
                    Delete(folder);
            }
        }

        /// <summary>Deletes folders of this kind whose app is gone. Nothing else in there is touched.</summary>
        internal static void Sweep(string shared)
        {
            try
            {
                foreach (DirectoryInfo folder in new DirectoryInfo(shared).EnumerateDirectories("axiom-agent-*"))
                {
                    if (Made.Match(folder.Name) is { Success: true } name && folder.LinkTarget == null && !StillRuns(name.Groups[1].Value, folder.CreationTimeUtc))
                        Delete(folder.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }

        private static bool StillRuns(string id, DateTime made)
        {
            if (!int.TryParse(id, out int number))
                return true;
            try
            {
                using Process process = Process.GetProcessById(number);
                // Another program may have got the number since.
                return process.StartTime.ToUniversalTime() <= made.AddSeconds(5);
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                return true;
            }
        }

        /// <summary>Deletes a folder this class made. A link in it goes, never what it leads to.</summary>
        internal static void Delete(string folder)
        {
            var info = new DirectoryInfo(folder);
            if (!Made.IsMatch(info.Name) || !info.Exists)
                return;
            Empty(info);
        }

        private static void Empty(DirectoryInfo folder)
        {
            try
            {
                if ((folder.Attributes & FileAttributes.ReparsePoint) == 0 && folder.LinkTarget == null)
                {
                    foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }).ToList())
                    {
                        if (entry is DirectoryInfo inner)
                        {
                            Empty(inner);
                            continue;
                        }
                        try
                        {
                            if (entry.LinkTarget == null && (entry.Attributes & FileAttributes.ReadOnly) != 0)
                                entry.Attributes = FileAttributes.Normal;
                            entry.Delete();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
                folder.Delete(recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Something still uses it: the next start tries again.
            }
        }
    }
}
