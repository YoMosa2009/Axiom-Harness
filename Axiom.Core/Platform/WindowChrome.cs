namespace Axiom.Core.Platform;

/// <summary>Who draws the window's title bar on Linux and macOS, and how much room it needs.</summary>
public static class WindowChrome
{
    /// <summary>The height of the app's bar, as on Windows.</summary>
    public const double BarHeight = 48;

    /// <summary>The close, minimize and zoom buttons of macOS, with the space around them.</summary>
    public const double MacButtonRoom = 78;

    private const double ResizeWidth = 4;

    private static readonly string[] Tiling = ["i3", "sway", "hyprland", "bspwm", "awesome", "qtile", "dwm", "xmonad", "herbstluftwm", "river", "niri"];

    /// <summary>Tiling desktops frame windows their own way (XDG_CURRENT_DESKTOP, parts split by ':' or '+').</summary>
    public static bool DesktopKeepsItsOwn(string? currentDesktop) =>
        (currentDesktop ?? string.Empty).Split(':', '+', ';').Any(part => Tiling.Contains(part.Trim(), StringComparer.OrdinalIgnoreCase));

    public static double LeftInset(bool mac, bool extended, bool fullScreen) => mac && extended && !fullScreen ? MacButtonRoom : 0;

    /// <summary>A thin edge around the content to resize by: the web view would take the pointer at the window's edge.</summary>
    public static double ResizeFrame(bool ownFrame, bool normal) => ownFrame && normal ? ResizeWidth : 0;
}
