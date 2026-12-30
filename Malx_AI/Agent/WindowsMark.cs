using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Malx_AI.Agent
{
    /// <summary>
    /// The mark ("low" integrity label) that lets a locked-in command change a folder. It takes nothing away from
    /// anybody. Windows starts a program that carries it locked in as well, so the programs a build leaves in the project
    /// lose it when no command runs: started by the person, they work as always.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static class WindowsMark
    {
        private const string FolderLabel = "S:(ML;OICI;NW;;;LW)", LowLabel = "S:(ML;;NW;;;LW)", NormalLabel = "S:(ML;;NW;;;ME)";
        private const int FileObject = 1, LabelInformation = 0x10;

        private sealed class Project
        {
            public int Running;
            public bool Swept;
            public List<string> Normal = [];
        }

        private static readonly ConcurrentDictionary<string, Project> Projects = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Marks a folder and everything in it, once. Returns why that is not possible, or null.</summary>
        /// <param name="own">A folder the app made for this.</param>
        /// <param name="unfinished">A file that exists while a large folder is being marked: if the app is closed meanwhile, it starts over.</param>
        public static string? Open(string folder, bool own = false, string? unfinished = null)
        {
            if (!own && TooBroad(folder) is { } broad)
                return broad;
            lock (Projects.GetOrAdd(folder, _ => new Project()))
            {
                try
                {
                    bool again = File.Exists(unfinished);
                    if (IsMarked(folder) && !again)
                        return null;
                    if (WrongDrive(folder) is { } wrong)
                        return wrong;
                    if (unfinished != null)
                        File.WriteAllBytes(unfinished, []);
                    int error = Mark(folder, FolderLabel);
                    if (error == 0 && again)
                        MarkRest(folder);
                    if (unfinished != null)
                        File.Delete(unfinished);
                    return error == 0 ? null : new Win32Exception(error).Message;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or PrivilegeNotHeldException)
                {
                    return ex.Message;
                }
            }
        }

        /// <summary>Why a project folder can never be marked, or null. Looks only; changes nothing.</summary>
        public static string? WhyNever(string folder) => TooBroad(folder) ?? (IsMarked(folder) ? null : WrongDrive(folder));

        private static string? WrongDrive(string folder)
        {
            string? drive = Path.GetPathRoot(folder);
            return string.IsNullOrEmpty(drive) || drive.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(drive) is not { DriveType: not DriveType.Network, DriveFormat: "NTFS" or "ReFS" }
                ? "the folder is on a drive without Windows file permissions."
                : null;
        }

        /// <summary>Marks what was moved into the project since: Windows keeps a moved file's old permissions.</summary>
        public static void Refresh(string folder)
        {
            lock (Projects.GetOrAdd(folder, _ => new Project()))
                MarkRest(folder);
        }

        // Windows passes a folder's mark on only when it changes, so what lacks it is marked one by one.
        private static void MarkRest(string folder)
        {
            foreach ((string path, bool isFolder) in Entries(folder))
            {
                if (!IsMarked(path))
                    Mark(path, isFolder ? FolderLabel : LowLabel);
            }
        }

        private static int Mark(string path, string label)
        {
            int error = SetLabel(path, label);
            if (error != 5)
                return error;
            // On other drives the person owns the files, but may not mark them before saying so.
            try { Grant(path, WindowsIdentity.GetCurrent().User!, FileSystemRights.TakeOwnership); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException) { return error; }
            return SetLabel(path, label);
        }

        /// <summary>A command starts: the programs in the project get their mark back, so that a build can replace them.</summary>
        public static void Begin(string root)
        {
            Project project = Projects.GetOrAdd(root, _ => new Project());
            lock (project)
            {
                if (project.Running++ > 0)
                    return;
                foreach (string program in project.Swept ? project.Normal : Programs(root))
                    Mark(program, LowLabel);
                project.Swept = true;
                project.Normal = [];
            }
        }

        /// <summary>The last command ended: the programs in the project are normal ones again.</summary>
        public static void End(string root)
        {
            Project project = Projects.GetOrAdd(root, _ => new Project());
            lock (project)
            {
                if (--project.Running > 0)
                    return;
                foreach (string program in Programs(root))
                {
                    if (Mark(program, NormalLabel) == 0)
                        project.Normal.Add(program);
                }
            }
        }

        // Everything in the folder, but never through a link: it can lead out of the project.
        private static IEnumerable<(string Path, bool IsFolder)> Entries(string root)
        {
            static bool IsLink(ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.ToFileSystemInfo().LinkTarget != null;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            return new FileSystemEnumerable<(string, bool)>(root, (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.IsDirectory), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !IsLink(ref entry),
                ShouldRecursePredicate = (ref FileSystemEntry entry) => !IsLink(ref entry)
            };
        }

        private static IEnumerable<string> Programs(string root)
        {
            try { return Entries(root).Where(entry => !entry.IsFolder && entry.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Path).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }

        private static string? TooBroad(string folder)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            bool In(string outer, string inner) => (inner.TrimEnd('\\') + "\\").StartsWith(outer.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
            bool Holds(Environment.SpecialFolder place) => Environment.GetFolderPath(place) is { Length: > 0 } path && (In(path, folder) || In(folder, path));
            bool tooBroad = folder.TrimEnd('\\').Length < 3 || In(folder, home) || WindowsBox.Data.Length > 0 && (In(folder, WindowsBox.Data) || In(WindowsBox.Data, folder))
                || Holds(Environment.SpecialFolder.Windows) || Holds(Environment.SpecialFolder.ProgramFiles) || Holds(Environment.SpecialFolder.ProgramFilesX86) || Holds(Environment.SpecialFolder.CommonApplicationData)
                // Hidden folders in the home folder hold keys, browser profiles and things that start by themselves.
                || In(home, folder) && folder[(home.TrimEnd('\\').Length + 1)..].StartsWith('.');
            return tooBroad ? "the folder holds more than one project." : null;
        }

        /// <summary>Lets Chat's code use its own folder. One name only: Windows refuses a restricted token a folder that names a container too.</summary>
        public static void Allow(string folder, string sid) => Grant(folder, new SecurityIdentifier(sid), FileSystemRights.Modify);

        /// <summary>Lets the container read a program's folder. False when only an administrator could allow that.</summary>
        public static bool AllowProgram(string folder)
        {
            try
            {
                Grant(folder, new SecurityIdentifier(WindowsBox.AppSid), FileSystemRights.ReadAndExecute, new SecurityIdentifier("S-1-15-2-1"));
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException)
            {
                return false;
            }
        }

        private static void Grant(string path, SecurityIdentifier who, FileSystemRights rights, SecurityIdentifier? orAlready = null)
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            FileSystemSecurity rules = info is DirectoryInfo folder ? folder.GetAccessControl(AccessControlSections.Access) : ((FileInfo)info).GetAccessControl(AccessControlSections.Access);
            bool known = rules.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Any(rule => (rule.IdentityReference == who || rule.IdentityReference == orAlready) && rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & rights) == rights);
            if (known)
                return;
            InheritanceFlags inherit = info is DirectoryInfo ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
            rules.AddAccessRule(new FileSystemAccessRule(who, rights, inherit, PropagationFlags.None, AccessControlType.Allow));
            if (info is DirectoryInfo directory)
                directory.SetAccessControl((DirectorySecurity)rules);
            else
                ((FileInfo)info).SetAccessControl((FileSecurity)rules);
        }

        /// <summary>The folder with every link in its path followed.</summary>
        internal static string Real(string folder)
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            nint handle = CreateFileW(full, 0, 7, 0, 3, 0x02000000, 0);
            if (handle == -1)
                return full;
            try
            {
                char[] name = new char[32768];
                int length = GetFinalPathNameByHandleW(handle, name, name.Length, 0);
                string real = length > 0 && length < name.Length ? new string(name, 0, length) : full;
                return real.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + real[8..] : real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..] : real;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        /// <summary>Where a path really leads, also when its last parts do not exist yet or a link in it leads to nothing.</summary>
        internal static string RealOf(string path)
        {
            string at = Path.GetFullPath(path), rest = string.Empty;
            for (int links = 0; links <= 40;)
            {
                if (Path.Exists(at))
                    return Path.TrimEndingDirectorySeparator(Real(at)) + rest;
                if (new FileInfo(at).LinkTarget is { } target)
                {
                    at = Path.GetFullPath(target, Path.GetDirectoryName(at)!);
                    links++;
                    continue;
                }
                if (Path.GetDirectoryName(at) is not { } parent)
                    return Path.TrimEndingDirectorySeparator(at) + rest;
                rest = "\\" + Path.GetFileName(at) + rest;
                at = parent;
            }
            throw new IOException("Too many links in " + path);
        }

        internal static bool IsMarked(string path) => Label(path)?.Contains(";LW)", StringComparison.Ordinal) == true;

        internal static string? Label(string path)
        {
            if (GetNamedSecurityInfoW(path, FileObject, LabelInformation, 0, 0, 0, 0, out nint descriptor) != 0)
                return null;
            try
            {
                if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(descriptor, 1, LabelInformation, out nint text, 0))
                    return null;
                try { return Marshal.PtrToStringUni(text); }
                finally { LocalFree(text); }
            }
            finally
            {
                LocalFree(descriptor);
            }
        }

        private static int SetLabel(string path, string label)
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(label, 1, out nint descriptor, 0))
                return Marshal.GetLastWin32Error();
            try
            {
                return GetSecurityDescriptorSacl(descriptor, out _, out nint list, out _) ? SetNamedSecurityInfoW(path, FileObject, LabelInformation, 0, 0, 0, list) : Marshal.GetLastWin32Error();
            }
            finally
            {
                LocalFree(descriptor);
            }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int GetNamedSecurityInfoW(string name, int type, int what, nint owner, nint group, nint access, nint label, out nint descriptor);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int SetNamedSecurityInfoW(string name, int type, int what, nint owner, nint group, nint access, nint label);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, int revision, out nint descriptor, nint length);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(nint descriptor, int revision, int what, out nint text, nint length);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetSecurityDescriptorSacl(nint descriptor, out bool present, out nint list, out bool standard);
        [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateFileW(string name, uint access, int share, nint security, int how, int flags, nint template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetFinalPathNameByHandleW(nint file, char[] name, int length, int flags);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    }
}
