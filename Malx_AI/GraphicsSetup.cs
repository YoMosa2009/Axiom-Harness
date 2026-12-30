using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Malx_AI
{
    /// <summary>
    /// A short code for the graphics cards, their drivers and the app's engine as they are now. As long as it stays the
    /// same, the last answer of <see cref="GraphicsCards"/> still holds. It says nothing about the computer by itself.
    /// </summary>
    internal static class GraphicsSetup
    {
        private static readonly string[] Variables = ["GGML_VK_VISIBLE_DEVICES", "VK_ICD_FILENAMES", "VK_DRIVER_FILES"];

        internal static string Read(string engineFile)
        {
            var parts = new List<string>();
            try
            {
                parts.Add(FileState(engineFile));
                parts.AddRange(Variables.Select(name => name + "=" + Environment.GetEnvironmentVariable(name)));
                parts.Add(Environment.OSVersion.VersionString);
                if (OperatingSystem.IsWindows())
                    parts.AddRange(WindowsCards());
                else if (OperatingSystem.IsLinux())
                    parts.AddRange(LinuxCards());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Never the same twice, so the cards are asked for again.
                parts.Add(Guid.NewGuid().ToString());
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));
        }

        private static string FileState(string file)
        {
            var info = new FileInfo(file);
            return info.Exists ? $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : file;
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static IEnumerable<string> WindowsCards()
        {
            const string machine = @"\Registry\Machine\";
            var found = new SortedSet<string>(StringComparer.Ordinal);
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            for (uint i = 0; EnumDisplayDevicesW(null, i, ref device, 0); i++)
            {
                string version = string.Empty;
                if (device.Key.StartsWith(machine, StringComparison.OrdinalIgnoreCase))
                {
                    using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(device.Key[machine.Length..]);
                    version = key?.GetValue("DriverVersion") as string ?? string.Empty;
                }
                found.Add($"{device.Id}|{device.Text}|{version}");
                device.Size = Marshal.SizeOf<DisplayDevice>();
            }
            return found;
        }

        private static IEnumerable<string> LinuxCards()
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            if (Directory.Exists("/sys/bus/pci/devices"))
                foreach (string device in Directory.GetDirectories("/sys/bus/pci/devices"))
                {
                    string Value(string name) => File.Exists(Path.Combine(device, name)) ? File.ReadAllText(Path.Combine(device, name)).Trim() : string.Empty;
                    // 0x03 is the PCI class of display controllers.
                    if (Value("class").StartsWith("0x03", StringComparison.Ordinal))
                        found.Add($"{Path.GetFileName(device)}|{Value("vendor")}|{Value("device")}|{Directory.ResolveLinkTarget(Path.Combine(device, "driver"), false)?.Name}");
                }
            foreach (string folder in new[] { "/usr/share/vulkan/icd.d", "/etc/vulkan/icd.d", "/usr/local/share/vulkan/icd.d" })
                if (Directory.Exists(folder))
                    foreach (string file in Directory.GetFiles(folder))
                        found.Add(FileState(file));
            if (File.Exists("/proc/driver/nvidia/version"))
                found.Add(File.ReadAllText("/proc/driver/nvidia/version"));
            return found;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
            public int State;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayDevicesW(string? device, uint number, ref DisplayDevice display, uint flags);
    }
}
