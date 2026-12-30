using System.Runtime.InteropServices;

namespace Axiom.Core.ComputerUse.X11;

/// <summary>What the window manager put around one of the app's own windows.</summary>
internal static class X11Frame
{
    /// <summary>The height of the frame's top edge (_NET_FRAME_EXTENTS); 0 where the manager names none.</summary>
    public static int TopExtent(nint window)
    {
        nint display = X.XOpenDisplay(0);
        if (display == 0)
            return 0;
        try
        {
            nint property = X.XInternAtom(display, "_NET_FRAME_EXTENTS", 1);
            if (property == 0 || X.XGetWindowProperty(display, window, property, 0, 4, 0, 0, out _, out int format, out nint count, out _, out nint data) != 0 || data == 0)
                return 0;
            try
            {
                // Left, right, top, bottom.
                return format == 32 && count == 4 ? (int)Marshal.ReadIntPtr(data, 2 * IntPtr.Size) : 0;
            }
            finally
            {
                _ = X.XFree(data);
            }
        }
        finally
        {
            _ = X.XCloseDisplay(display);
        }
    }
}
