using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinForms = System.Windows.Forms;

namespace Malx_AI
{
    /// <summary>The cat in a small window of its own, on top of the others. Drag it anywhere; a click opens the app.</summary>
    internal sealed class CatWindow : Window
    {
        private const double Edge = 24;
        private readonly CatFace _cat = new() { Width = 72, Height = 72, HasLawn = false };
        private readonly TextBlock _title = Text(15, FontWeights.Bold);
        private readonly TextBlock _words = Text(11.5, FontWeights.Normal);
        private readonly string? _saved;

        /// <param name="saved">Where it was left: "x,y" in screen pixels.</param>
        public CatWindow(string? saved)
        {
            _saved = saved;
            Title = "Yardcat";
            Width = 276;
            Height = 100;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SetResourceReference(FontFamilyProperty, "AppUiFont");
            // The lower right corner, unless SourceInitialized finds a better place.
            Left = SystemParameters.WorkArea.Right - Width - Edge;
            Top = SystemParameters.WorkArea.Bottom - Height - Edge;

            _words.LineHeight = 15;
            _words.MaxHeight = 45;
            _words.Margin = new Thickness(0, 2, 0, 0);
            _words.TextWrapping = TextWrapping.Wrap;
            _words.TextTrimming = TextTrimming.CharacterEllipsis;

            var close = new Button
            {
                Width = 22, Height = 22, Padding = new Thickness(0), Margin = new Thickness(0, 6, 6, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Close the cat's window",
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M0,0 L8,8 M8,0 L0,8"), Stroke = CatFace.Paint(CatMoods.Hedge), StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                },
            };
            close.SetResourceReference(StyleProperty, "SubtleButtonStyle");
            AutomationProperties.SetName(close, "Close the cat's window");
            close.Click += (_, _) => Dismissed?.Invoke();

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 24, 0), Children = { _title, _words } };
            AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite);
            Grid.SetColumn(text, 1);
            var row = new Grid { Margin = new Thickness(14, 0, 0, 0), ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() }, Children = { _cat, text } };
            Content = new Border
            {
                Background = CatFace.Paint(CatMoods.Lawn), CornerRadius = new CornerRadius(22), Cursor = Cursors.Hand,
                Child = new Grid { Children = { row, close } },
            };
            SourceInitialized += (_, _) => PutBack();
        }

        public event Action? Dismissed, Clicked;

        /// <summary>It was dragged somewhere: "x,y" in screen pixels.</summary>
        public event Action<string>? Moved;

        public void Show(CatMood mood, string words)
        {
            bool changed = _title.Text != CatMoods.Title(mood);
            _cat.Mood = mood;
            _title.Text = CatMoods.Title(mood);
            _words.Text = words;
            if (changed && AutomationProperties.GetLiveSetting(_title) == AutomationLiveSetting.Polite)
                System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(_title)?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        }

        private static TextBlock Text(double size, FontWeight weight) => new() { FontSize = size, FontWeight = weight, Foreground = CatFace.Paint(CatMoods.Cat) };

        /// <summary>Where it was left, if that is still on a screen.</summary>
        private void PutBack()
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExToolWindow); // Not in Alt+Tab.
            string[] parts = (_saved ?? string.Empty).Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y)
                && WinForms.Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(x + 40, y + 40)))
                SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (e.Handled || e.ButtonState != MouseButtonState.Pressed)
                return;
            (double left, double top) = (Left, Top);
            try
            {
                DragMove(); // Returns when the button is let go.
            }
            catch (InvalidOperationException)
            {
                return; // The button was already up again.
            }
            if (left == Left && top == Top)
            {
                Clicked?.Invoke();
                return;
            }
            Point corner = PointToScreen(new Point(0, 0));
            Moved?.Invoke($"{(int)corner.X},{(int)corner.Y}");
        }

        private const int GwlExStyle = -20, WsExToolWindow = 0x80;
        private const uint SwpNoSize = 0x1, SwpNoZOrder = 0x4, SwpNoActivate = 0x10;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr window, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
