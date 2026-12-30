using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Axiom.Core.ComputerUse.Wayland;
using Tmds.DBus.Protocol;

namespace Axiom.Core.Platform;

/// <summary>Whether the system asks for less motion, as Windows' "Animation effects" switch does for the WPF app.</summary>
public static class MotionPreference
{
    public static bool Reduced(uint? portalReducedMotion, bool? gnomeAnimations) => portalReducedMotion == 1 || gnomeAnimations == false;

    public static bool? GsettingsBool(string output) => output.Trim() switch { "true" => true, "false" => false, _ => null };

    /// <summary>False where the system has no such setting or does not answer.</summary>
    public static async Task<bool> ReadAsync()
    {
        if (OperatingSystem.IsMacOS())
            return MacReducesMotion();
        if (!OperatingSystem.IsLinux())
            return false;
        uint? reduced = null;
        bool? animations = null;
        try
        {
            if (DBusAddress.Session is { } address)
            {
                using var bus = new DBusConnection(address);
                await bus.ConnectAsync().ConfigureAwait(false);
                if (await PortalAsync(bus, "org.freedesktop.appearance", "reduced-motion").ConfigureAwait(false) is { Type: VariantValueType.UInt32 } number)
                    reduced = number.GetUInt32();
                if (await PortalAsync(bus, "org.gnome.desktop.interface", "enable-animations").ConfigureAwait(false) is { Type: VariantValueType.Bool } flag)
                    animations = flag.GetBool();
            }
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or IOException)
        {
        }
        animations ??= await GsettingsAsync().ConfigureAwait(false);
        return Reduced(reduced, animations);
    }

    private static async Task<VariantValue?> PortalAsync(DBusConnection bus, string group, string key)
    {
        try
        {
            return await DBusCalls.CallAsync(bus, "org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.Settings", "ReadOne", "ss",
                (ref MessageWriter w) => { w.WriteString(group); w.WriteString(key); },
                static (Message m, object? _) => m.GetBodyReader().ReadVariantValue()).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException)
        {
            return null;
        }
    }

    private static async Task<bool?> GsettingsAsync()
    {
        try
        {
            var start = new ProcessStartInfo("gsettings", ["get", "org.gnome.desktop.interface", "enable-animations"]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using Process? process = Process.Start(start);
            if (process == null)
                return null;
            string output = await process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            return GsettingsBool(output);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or TimeoutException)
        {
            return null;
        }
    }

    private static bool MacReducesMotion()
    {
        // NSWorkspace.sharedWorkspace.accessibilityDisplayShouldReduceMotion. AppKit is loaded by then: the app has a window.
        nint workspaceClass = objc_getClass("NSWorkspace");
        if (workspaceClass == 0)
            return false;
        nint workspace = objc_msgSend(workspaceClass, sel_registerName("sharedWorkspace"));
        return workspace != 0 && objc_msgSendBool(workspace, sel_registerName("accessibilityDisplayShouldReduceMotion")) != 0;
    }

    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint objc_msgSend(nint target, nint selector);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")] private static extern byte objc_msgSendBool(nint target, nint selector);
}
