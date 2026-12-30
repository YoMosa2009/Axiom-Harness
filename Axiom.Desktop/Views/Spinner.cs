using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Styling;

namespace Axiom.Desktop.Views;

/// <summary>The turning ring of the Windows composer while a reply or a task runs. It turns only while it can be seen.</summary>
internal sealed class Spinner : Panel
{
    private readonly Canvas _ring = new() { Width = 24, Height = 24 };
    private CancellationTokenSource? _turning;
    private Window? _window;

    public Spinner()
    {
        Width = Height = 18;
        Ellipse track = new() { Width = 20, Height = 20, StrokeThickness = 2.2, Opacity = 0.24 };
        Avalonia.Controls.Shapes.Path arc = new() { Data = Geometry.Parse("M12,2 A10,10 0 0 1 21.2,8"), StrokeThickness = 2.8, StrokeLineCap = PenLineCap.Round };
        track[!Shape.StrokeProperty] = arc[!Shape.StrokeProperty] = this.GetResourceObservable("PrimaryAccentBrush").ToBinding();
        Canvas.SetLeft(track, 2);
        Canvas.SetTop(track, 2);
        _ring.Children.Add(track);
        _ring.Children.Add(arc);
        Children.Add(new Viewbox { Child = _ring });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window != null)
            _window.PropertyChanged += OnWindowChanged;
        Turn();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window != null)
            _window.PropertyChanged -= OnWindowChanged;
        _window = null;
        Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
            Turn();
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty)
            Turn();
    }

    private void Turn()
    {
        if (!IsVisible || !Motion.Shows(this))
        {
            Stop();
            return;
        }
        if (_turning != null)
            return;
        _turning = new CancellationTokenSource();
        _ = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(900),
            // Avalonia refuses to run an endless one with RunAsync.
            IterationCount = new IterationCount(1_000_000),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(RotateTransform.AngleProperty, 0d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(RotateTransform.AngleProperty, 360d) } },
            },
        }.RunAsync(_ring, _turning.Token);
    }

    private void Stop()
    {
        _turning?.Cancel();
        _turning = null;
    }
}
