using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Malx_AI;

namespace Axiom.Desktop.Views;

/// <summary>The cat in a small window of its own, on top of the others. Drag it anywhere; a click opens the app.</summary>
internal sealed class CatWindow : Window
{
    private const double Edge = 24;
    private readonly CatFace _cat = new() { Width = 72, Height = 72, HasLawn = false };
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeight.Bold, Foreground = Brush.Parse(CatMoods.Cat) };
    private readonly TextBlock _words = new()
    {
        FontSize = 11.5, LineHeight = 15, MaxLines = 3, Margin = new Thickness(0, 2, 0, 0),
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush.Parse(CatMoods.Cat),
    };
    private Point? _pressed;

    public CatWindow()
    {
        Title = "Yardcat";
        Width = 276;
        Height = 100;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        CanResize = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var close = new Button
        {
            Width = 22, Height = 22, Padding = new Thickness(0), Margin = new Thickness(0, 6, 6, 0), FontSize = 10, Content = "✕", CornerRadius = new CornerRadius(11),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brush.Parse(CatMoods.Hedge),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(close, "Close the cat's window");
        AutomationProperties.SetName(close, "Close the cat's window");
        close.Click += (_, _) => Dismissed?.Invoke();

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 24, 0), Children = { _title, _words } };
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        Grid.SetColumn(text, 1);
        Content = new Border
        {
            Background = Brush.Parse(CatMoods.Lawn), CornerRadius = new CornerRadius(22), Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Panel
            {
                Children =
                {
                    new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(14, 0, 0, 0), Children = { _cat, text } },
                    close,
                },
            },
        };
        PositionChanged += (_, _) => { if (IsVisible) Moved?.Invoke(Position); };
    }

    public event Action? Dismissed, Clicked;
    public event Action<PixelPoint>? Moved;

    public void Show(CatMood mood, string words)
    {
        _cat.Mood = mood;
        _title.Text = CatMoods.Title(mood);
        _words.Text = words;
    }

    /// <summary>Where it was left, if that is still on a screen; otherwise the lower right corner.</summary>
    public void Place(string? saved)
    {
        string[] parts = (saved ?? string.Empty).Split(',');
        if (parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y)
            && Screens.All.Any(screen => screen.WorkingArea.Contains(new PixelPoint(x + 40, y + 40))))
        {
            Position = new PixelPoint(x, y);
            return;
        }
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is { } main)
            Position = new PixelPoint(main.WorkingArea.Right - (int)((Width + Edge) * main.Scaling), main.WorkingArea.Bottom - (int)((Height + Edge) * main.Scaling));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            (_pressed, _lastPress) = (e.GetPosition(this), e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressed is not { } from || Math.Abs(e.GetPosition(this).X - from.X) + Math.Abs(e.GetPosition(this).Y - from.Y) < 5)
            return;
        _pressed = null;
        if (_lastPress != null)
            BeginMoveDrag(_lastPress);
    }

    private PointerPressedEventArgs? _lastPress;

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed != null && !e.Handled)
            Clicked?.Invoke();
        _pressed = null;
    }
}
