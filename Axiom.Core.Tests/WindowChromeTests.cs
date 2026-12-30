using Axiom.Core.Platform;
using Xunit;

namespace Axiom.Core.Tests;

public sealed class WindowChromeTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("GNOME", false)]
    [InlineData("ubuntu:GNOME", false)]
    [InlineData("KDE", false)]
    [InlineData("XFCE", false)]
    [InlineData("i3", true)]
    [InlineData("sway", true)]
    [InlineData("Hyprland", true)]
    [InlineData("none+bspwm", true)]
    public void TilingDesktopsKeepTheirOwnDecorations(string? desktop, bool keeps) =>
        Assert.Equal(keeps, WindowChrome.DesktopKeepsItsOwn(desktop));

    [Fact]
    public void RoomForTheMacButtonsOnlyWhileTheyAreThere()
    {
        Assert.Equal(WindowChrome.MacButtonRoom, WindowChrome.LeftInset(mac: true, extended: true, fullScreen: false));
        Assert.Equal(0, WindowChrome.LeftInset(mac: true, extended: true, fullScreen: true));
        Assert.Equal(0, WindowChrome.LeftInset(mac: true, extended: false, fullScreen: false));
        Assert.Equal(0, WindowChrome.LeftInset(mac: false, extended: true, fullScreen: false));
    }

    [Fact]
    public void ResizeFrameOnlyForAnOwnFrameThatIsNotMaximized()
    {
        Assert.True(WindowChrome.ResizeFrame(ownFrame: true, normal: true) > 0);
        Assert.Equal(0, WindowChrome.ResizeFrame(ownFrame: true, normal: false));
        Assert.Equal(0, WindowChrome.ResizeFrame(ownFrame: false, normal: true));
    }
}
