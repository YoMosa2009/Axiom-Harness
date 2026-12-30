using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Axiom.Core.ComputerUse.X11;
using Axiom.Core.Platform;

namespace Axiom.Desktop.Views;

/// <summary>The app's bar as the title bar: on macOS the content reaches into it and the system's three buttons stay; on
/// Linux the app draws minimize, maximize and close and lets itself be moved and resized. A system that will not have
/// that keeps its own title bar above the bar.</summary>
public sealed partial class MainWindow
{
    private bool _ownFrame;

#if DEV_SCRIPT
    internal string TitleBarState => $"own={_ownFrame} buttons={WindowButtons.IsVisible} extended={IsExtendedIntoWindowDecorations} room={TrafficLightRoom.Width} state={WindowState} top="
        + (OperatingSystem.IsLinux() && TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle ? X11Frame.TopExtent(handle.Handle) : 0);
#endif

    private void SetUpTitleBar()
    {
        if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = WindowChrome.BarHeight;
            // Dragging and the double click are the system's on the parts that carry this role.
            WindowDecorationProperties.SetElementRole(TitleBar, WindowDecorationsElementRole.TitleBar);
            WindowDecorationProperties.SetElementRole(HeaderTitle, WindowDecorationsElementRole.TitleBar);
        }
        else if (OperatingSystem.IsLinux() && !WindowChrome.DesktopKeepsItsOwn(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")))
            SetOwnFrame();

        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == IsExtendedIntoWindowDecorationsProperty)
                ArrangeTitleBar();
        };
        ArrangeTitleBar();
    }

    private void SetOwnFrame()
    {
        _ownFrame = true;
        WindowDecorations = WindowDecorations.None;
        WindowButtons.IsVisible = true;
        Frame.Background = null;
        Frame.BorderBrush = null;
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) => ToggleMaximized();
        WindowCloseButton.Click += (_, _) => Close();
        TitleBar.PointerPressed += OnTitleBarPressed;
        TitleBar.ContextMenu = WindowMenu();
        AddGrips();
        Opened += (_, _) => DispatcherTimer.RunOnce(KeepTheSystemsBarIfItStayed, TimeSpan.FromMilliseconds(600));
    }

    /// <summary>A window manager that draws its bar all the same gets the window back: never two bars with buttons.</summary>
    private void KeepTheSystemsBarIfItStayed()
    {
        if (!_ownFrame || TryGetPlatformHandle() is not { HandleDescriptor: "XID" } handle || X11Frame.TopExtent(handle.Handle) <= 0)
            return;
        _ownFrame = false;
        WindowDecorations = WindowDecorations.Full;
        WindowButtons.IsVisible = false;
        TitleBar.ContextMenu = null;
        ArrangeTitleBar();
    }

    private void ArrangeTitleBar()
    {
        TrafficLightRoom.Width = WindowChrome.LeftInset(OperatingSystem.IsMacOS(), IsExtendedIntoWindowDecorations, WindowState == WindowState.FullScreen);
        bool maximized = WindowState == WindowState.Maximized;
        double edge = WindowChrome.ResizeFrame(_ownFrame && CanResize, WindowState == WindowState.Normal);
        Frame.Padding = new Thickness(edge);
        Grips.IsVisible = edge > 0;
        MaximizeGlyph.Data = Geometry.Parse(maximized ? "M2.5,2.5 V0.5 H9.5 V7.5 H7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z" : "M0.5,0.5 H9.5 V9.5 H0.5 Z");
        string tip = maximized ? "Restore" : "Maximize";
        ToolTip.SetTip(MaximizeButton, tip);
        AutomationProperties.SetName(MaximizeButton, tip);
    }

    private void ToggleMaximized()
    {
        if (CanResize)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_ownFrame || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null)
            return;
        if (e.ClickCount == 2)
            ToggleMaximized();
        else
            BeginMoveDrag(e);
        e.Handled = true;
    }

    // The window manager's own menu cannot be asked for, so the bar offers the same three things itself.
    private ContextMenu WindowMenu()
    {
        var minimize = new MenuItem { Header = "Minimize" };
        var maximize = new MenuItem { Header = "Maximize or restore" };
        var close = new MenuItem { Header = "Close" };
        minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        maximize.Click += (_, _) => ToggleMaximized();
        close.Click += (_, _) => Close();
        return new ContextMenu { ItemsSource = new[] { minimize, maximize, close } };
    }

    private void AddGrips()
    {
        const double edge = 4, corner = 10;
        void Grip(WindowEdge side, StandardCursorType cursor, HorizontalAlignment x, VerticalAlignment y, double width, double height)
        {
            var grip = new Border { Background = Brushes.Transparent, HorizontalAlignment = x, VerticalAlignment = y, Cursor = new Cursor(cursor) };
            if (!double.IsNaN(width))
                grip.Width = width;
            if (!double.IsNaN(height))
                grip.Height = height;
            grip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                    return;
                BeginResizeDrag(side, e);
                e.Handled = true;
            };
            Grips.Children.Add(grip);
        }
        // The grips lie in the frame's padding, outside the content.
        Grips.Margin = new Thickness(-edge);
        Grip(WindowEdge.North, StandardCursorType.TopSide, HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, edge);
        Grip(WindowEdge.South, StandardCursorType.BottomSide, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, edge);
        Grip(WindowEdge.West, StandardCursorType.LeftSide, HorizontalAlignment.Left, VerticalAlignment.Stretch, edge, double.NaN);
        Grip(WindowEdge.East, StandardCursorType.RightSide, HorizontalAlignment.Right, VerticalAlignment.Stretch, edge, double.NaN);
        Grip(WindowEdge.NorthWest, StandardCursorType.TopLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Top, corner, edge);
        Grip(WindowEdge.NorthEast, StandardCursorType.TopRightCorner, HorizontalAlignment.Right, VerticalAlignment.Top, corner, edge);
        Grip(WindowEdge.SouthWest, StandardCursorType.BottomLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Bottom, corner, edge);
        Grip(WindowEdge.SouthEast, StandardCursorType.BottomRightCorner, HorizontalAlignment.Right, VerticalAlignment.Bottom, corner, edge);
    }
}
