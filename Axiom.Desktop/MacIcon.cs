using System.Diagnostics;
using System.Runtime.InteropServices;
using Axiom.Core.Updates;

namespace Axiom.Desktop;

/// <summary>
/// macOS remembers an app's icon by its place, so after an update in place the Dock still shows the icon of the version
/// before, also at later starts. So the app shows its own picture at every start, and after an update macOS reads the bundle again.
/// </summary>
internal static class MacIcon
{
    private const string Register = "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister";

    public static void Show(PortInstall install, bool updated)
    {
        if (!OperatingSystem.IsMacOS() || !install.IsMac)
            return;
        try
        {
            nint name = Marshal.StringToCoTaskMemUTF8(Path.Combine(install.Root, "Contents", "Resources", "Yardcat.icns"));
            nint path = objc_msgSend(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), name);
            Marshal.FreeCoTaskMem(name);
            nint picture = objc_msgSend(objc_msgSend(objc_getClass("NSImage"), sel_registerName("alloc")), sel_registerName("initWithContentsOfFile:"), path);
            if (picture != 0)
                objc_msgSend(objc_msgSend(objc_getClass("NSApplication"), sel_registerName("sharedApplication")), sel_registerName("setApplicationIconImage:"), picture);
            if (!updated)
                return;
            Directory.SetLastWriteTimeUtc(install.Root, DateTime.UtcNow);
            using Process? started = Process.Start(new ProcessStartInfo(Register, ["-f", install.Root]) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Only the picture stays the old one a while longer.
        }
    }

    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint objc_msgSend(nint target, nint selector, nint value = 0);
}
