using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Axiom.Core.Platform;
using System.Runtime.CompilerServices;

namespace Axiom.Desktop.Views;

/// <summary>The short fades and slides of the Windows app. None runs when the system asks for less motion or the window is
/// not on the screen, and none holds anything up.</summary>
internal static class Motion
{
    private static readonly ConditionalWeakTable<Control, CancellationTokenSource> Leaving = [];
    private static bool _reading;

    /// <summary>False when the system asks for less motion.</summary>
    public static bool Enabled { get; private set; } = true;

    /// <summary>Asks the system again; the setting can change while the app runs.</summary>
    public static async void Refresh()
    {
        if (_reading)
            return;
        _reading = true;
        try
        {
            bool reduced = await Task.Run(MotionPreference.ReadAsync);
            Enabled = !reduced;
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>Menus, drop-downs and tooltips fade in.</summary>
    public static void FadePopups() => Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, e) =>
    {
        if (e.NewValue is true && popup.Child is { } child)
            Appear(child, milliseconds: 150);
    });

    public static bool Shows(Visual visual) =>
        Enabled && TopLevel.GetTopLevel(visual) is { } top && (top is not Window window || window is { IsVisible: true, WindowState: not WindowState.Minimized });

    public static void Appear(Control control, double fromX = 0, double fromY = 0, int milliseconds = 180)
    {
        Stay(control);
        if (Shows(control))
            _ = Between(fromX, fromY, 0, 0, 0, 1, milliseconds, new CubicEaseOut()).RunAsync(control);
    }

    /// <summary>Calls off a <see cref="Disappear"/> that is still running.</summary>
    public static void Stay(Control control)
    {
        if (!Leaving.TryGetValue(control, out CancellationTokenSource? leaving))
            return;
        Leaving.Remove(control);
        leaving.Cancel();
    }

    /// <summary>Fades out and then calls <paramref name="gone"/>, which hides or removes it. At once when nothing may move.</summary>
    public static async void Disappear(Control control, Action gone, double toX = 0, double toY = 0, int milliseconds = 140)
    {
        if (Leaving.TryGetValue(control, out _))
            return;
        if (!Shows(control))
        {
            gone();
            return;
        }
        var leaving = new CancellationTokenSource();
        Leaving.Add(control, leaving);
        control.IsHitTestVisible = false;
        try
        {
            // The delay ends it where no frame is drawn, as on a locked screen.
            await Task.WhenAny(Between(0, 0, toX, toY, 1, 0, milliseconds, new CubicEaseIn()).RunAsync(control, leaving.Token), Task.Delay(milliseconds + 200));
        }
        finally
        {
            control.IsHitTestVisible = true;
        }
        if (leaving.IsCancellationRequested)
            return;
        Leaving.Remove(control);
        gone();
    }

    /// <summary>The small give of the send button.</summary>
    public static void Pulse(Control control)
    {
        if (!Shows(control))
            return;
        KeyFrame Frame(double at, double scale, double opacity) => new()
        {
            Cue = new Cue(at),
            Setters = { new Setter(ScaleTransform.ScaleXProperty, scale), new Setter(ScaleTransform.ScaleYProperty, scale), new Setter(Visual.OpacityProperty, opacity) },
        };
        _ = new Animation { Duration = TimeSpan.FromMilliseconds(320), Easing = new QuadraticEaseOut(), Children = { Frame(0, 1, 1), Frame(0.5, 0.94, 0.85), Frame(1, 1, 1) } }.RunAsync(control);
    }

    private static Animation Between(double fromX, double fromY, double toX, double toY, double fromOpacity, double toOpacity, int milliseconds, Easing easing) => new()
    {
        Duration = TimeSpan.FromMilliseconds(milliseconds),
        Easing = easing,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, fromOpacity), new Setter(TranslateTransform.XProperty, fromX), new Setter(TranslateTransform.YProperty, fromY) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, toOpacity), new Setter(TranslateTransform.XProperty, toX), new Setter(TranslateTransform.YProperty, toY) } },
        },
    };
}
