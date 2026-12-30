using System.IO;
using Microsoft.Win32;

namespace Malx_AI
{
    /// <summary>
    /// The names that Setup gave to the shortcuts and to the entry in Windows' list of apps. An update inside the app
    /// changes only the program folder, so without this they would keep the app's former name.
    /// </summary>
    internal static class InstalledNames
    {
        internal const string FormerName = "Axiom";
        internal const string Name = "Yardcat";
        // AppId in installer\Axiom.iss, with the ending that Inno Setup adds.
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F3A2C1E-8B7D-4E5A-9C0F-2D4B6A8E1F37}_is1";

        internal static void Refresh(string version)
        {
            try
            {
                string folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
                RenameShortcuts(folder, [Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)]);
                RefreshEntry(UninstallKey, folder, version);
            }
            catch (Exception ex)
            {
                // A shortcut with the former name still works.
                _ = BackendLogService.LogErrorAsync("InstalledNames.Refresh", ex);
            }
        }

        /// <summary>The installed copy's entry in Windows' list of apps: its name, and the version it was updated to.</summary>
        internal static void RefreshEntry(string entry, string programFolder, string version)
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(entry);
            if (key?.GetValue("InstallLocation") is not string place || !SamePath(place, programFolder))
                return;
            bool formerName = key.GetValue("DisplayName") as string == FormerName;
            if (!formerName && key.GetValue("DisplayVersion") as string == version)
                return;
            using RegistryKey? open = Registry.CurrentUser.OpenSubKey(entry, writable: true);
            if (formerName)
                open?.SetValue("DisplayName", Name);
            open?.SetValue("DisplayVersion", version);
        }

        /// <summary>Only the shortcut that Setup made, and only where it starts the copy in this folder.</summary>
        internal static void RenameShortcuts(string programFolder, IEnumerable<string> places)
        {
            string program = Path.Combine(programFolder, UpdateApplyService.MainExecutableFileName);
            if (!File.Exists(program))
                return;
            foreach (string place in places)
            {
                string former = Path.Combine(place, FormerName + ".lnk"), current = Path.Combine(place, Name + ".lnk");
                if (!File.Exists(former) || ShortcutTarget(former) is not { } target
                    || !UpdateApplyService.OlderExecutableFileNames.Any(name => SamePath(target, Path.Combine(programFolder, name))))
                    continue;
                if (!File.Exists(current))
                    WriteShortcut(current, program, programFolder);
                File.Delete(former);
            }
        }

        internal static string? ShortcutTarget(string path) => Shortcut(path).TargetPath as string;

        internal static void WriteShortcut(string path, string program, string folder)
        {
            dynamic shortcut = Shortcut(path);
            shortcut.TargetPath = program;
            shortcut.WorkingDirectory = folder;
            shortcut.Save();
        }

        private static dynamic Shortcut(string path)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
            return shell.CreateShortcut(path);
        }

        private static bool SamePath(string one, string other) => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(one)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(other)), StringComparison.OrdinalIgnoreCase);
    }
}
