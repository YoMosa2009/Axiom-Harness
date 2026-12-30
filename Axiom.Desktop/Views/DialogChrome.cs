using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Axiom.Desktop.Views;

/// <summary>The frame of the Windows dialogs: no system title bar, a slim header with the title and a ×, moved by that header.</summary>
internal static class DialogChrome
{
    private const double HeaderHeight = 34, Radius = 12;

    /// <summary>Call when the window has its size and content.</summary>
    public static void Apply(Window window, string background = "NotebookSurfaceBrush")
    {
        if (window.Content is not Control content)
            return;
        window.WindowDecorations = WindowDecorations.None;
        if (window.SizeToContent is not (SizeToContent.Height or SizeToContent.WidthAndHeight))
        {
            window.Height += HeaderHeight;
            if (window.MinHeight > 0)
                window.MinHeight += HeaderHeight;
        }

        var close = new Button
        {
            Content = "✕", Width = 30, Height = 28, Padding = default, Margin = new Thickness(0, 0, 6, 0), FontSize = 11,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Theme = (ControlTheme)Application.Current!.FindResource("QuietButton")!,
        };
        ToolTip.SetTip(close, "Close");
        AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => window.Close();
        DockPanel.SetDock(close, Dock.Right);
        var title = new TextBlock { FontSize = 11.5, FontWeight = FontWeight.Medium, Margin = new Thickness(16, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title[!TextBlock.TextProperty] = window.GetObservable(Window.TitleProperty).ToBinding();
        title[!TextBlock.ForegroundProperty] = title.GetResourceObservable("DarkSecondaryBrush").ToBinding();
        var header = new DockPanel { Height = HeaderHeight, Background = Brushes.Transparent, Children = { close, title } };
        header.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
                window.BeginMoveDrag(e);
        };
        DockPanel.SetDock(header, Dock.Top);

        window.Content = null;
        var frame = new Border { BorderThickness = new Thickness(1), Child = new DockPanel { Children = { header, content } } };
        frame[!Border.BackgroundProperty] = frame.GetResourceObservable(background).ToBinding();
        frame[!Border.BorderBrushProperty] = frame.GetResourceObservable("NotebookBorderBrush").ToBinding();
        window.Content = frame;

        window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        window.Background = Brushes.Transparent;
        // Round corners only where the desktop can show what is behind them.
        window.Opened += (_, _) =>
        {
            if (window.ActualTransparencyLevel == WindowTransparencyLevel.Transparent)
                frame.CornerRadius = new CornerRadius(Radius);
            else
                window.Background = frame.Background;
            Motion.Appear(frame, fromY: 8);
        };
    }
}
