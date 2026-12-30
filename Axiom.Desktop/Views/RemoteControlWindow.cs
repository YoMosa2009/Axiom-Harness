using System.Net.Sockets;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Malx_AI;
using Malx_AI.Remote;
using Path = Avalonia.Controls.Shapes.Path;

namespace Axiom.Desktop.Views;

/// <summary>Turns the Remote Control on, shows the code to scan and who is connected. Closing it leaves the Remote Control on.</summary>
internal sealed class RemoteControlWindow : Window
{
    private readonly RemoteControl _remote;
    private readonly TextBlock _problem, _codeLine;
    private readonly Path _code = new() { Fill = Avalonia.Media.Brush.Parse(CatMoods.Cat) };
    private readonly Canvas _codeBox = new();
    private readonly StackPanel _codePart, _phones = new() { Spacing = 6 };
    private readonly ComboBox _networks = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _newCode, _off;
    private string? _drawn, _listed;

    public RemoteControlWindow(RemoteControl remote)
    {
        _remote = remote;
        Title = RemoteTexts.Title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = Resource("NotebookBackgroundBrush");
        this[!ForegroundProperty] = Resource("NotebookTextBrush");
        this[!FontFamilyProperty] = Resource("AppUiFont");

        _problem = Text(13, "NotebookTextBrush");
        _problem.IsVisible = false;
        _codeLine = Text(12, "DarkSecondaryBrush");
        AutomationProperties.SetLiveSetting(_codeLine, AutomationLiveSetting.Polite);
        _codeBox.Children.Add(_code);
        // Black on white in every theme: cameras need the contrast.
        var card = new Border { Width = 244, Height = 244, CornerRadius = new CornerRadius(12), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Child = new Viewbox { Margin = new Thickness(2), Child = _codeBox } };
        AutomationProperties.SetName(card, "QR code for the phone");
        TextBlock scan = Text(13, "NotebookTextBrush"), trust = Text(11.5, "MutedTextBrush");
        scan.Text = RemoteTexts.Scan;
        trust.Text = RemoteTexts.Trust;
        _codePart = new StackPanel { Spacing = 14, Children = { card, scan } };

        IReadOnlyList<RemoteNetwork> networks = RemoteNetworks.Find();
        _networks.ItemsSource = networks;
        _networks.SelectedItem = networks.FirstOrDefault(network => remote.Address.StartsWith($"http://{network.Address}:", StringComparison.Ordinal)) ?? networks.FirstOrDefault();
        _networks.SelectionChanged += (_, _) =>
        {
            // Another network is another server: phones scan again.
            _remote.Stop();
            TurnOn();
        };
        AutomationProperties.SetName(_networks, RemoteTexts.Network);
        var label = new TextBlock { Text = RemoteTexts.Network, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };

        _newCode = Make(RemoteTexts.AnotherPhone, () => _remote.NewCode());
        _off = Make(RemoteTexts.TurnOff, () =>
        {
            _remote.Stop();
            Close();
        });
        Grid.SetColumn(_off, 2);
        var rows = new StackPanel
        {
            Margin = new Thickness(22, 18, 22, 20),
            Spacing = 12,
            Children =
            {
                _problem, _codePart, _codeLine,
                new DockPanel { IsVisible = networks.Count > 1, Children = { label, _networks } },
                _phones, trust,
                new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Margin = new Thickness(0, 4, 0, 0), Children = { _newCode, _off } },
            },
        };
        Content = rows;
        DialogChrome.Apply(this, "NotebookBackgroundBrush");

        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => Draw();
        clock.Start();
        _remote.Changed += RemoteChanged;
        Closed += (_, _) =>
        {
            clock.Stop();
            _remote.Changed -= RemoteChanged;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
        if (_remote.IsOn)
            Draw();
        else
            TurnOn();
    }

    private Avalonia.Data.BindingBase Resource(string key) => this.GetResourceObservable(key).ToBinding();

    private TextBlock Text(double size, string brush) => new() { FontSize = size, TextWrapping = TextWrapping.Wrap, [!TextBlock.ForegroundProperty] = Resource(brush) };

    private static Button Make(string text, Action click)
    {
        var button = new Button { Content = text, Height = 32, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Theme = Application.Current!.FindResource("SubtleButton") as ControlTheme };
        button.Click += (_, _) => click();
        return button;
    }

    private void RemoteChanged() => Dispatcher.UIThread.Post(Draw);

    private void TurnOn()
    {
        string? problem = null;
        if (_networks.SelectedItem is not RemoteNetwork network)
            problem = RemoteTexts.NoNetwork;
        else
        {
            try
            {
                _remote.Start(network.Address);
            }
            catch (SocketException ex)
            {
                problem = "Remote Control could not start: " + ex.Message;
            }
        }
        _problem.Text = problem;
        _problem.IsVisible = problem != null;
        _codeLine.IsVisible = _off.IsEnabled = _newCode.IsEnabled = problem == null;
        Draw();
    }

    private void Draw()
    {
        string? link = _remote.Link;
        _codePart.IsVisible = link != null;
        if (link != null && link != _drawn)
        {
            (string shape, int size) = RemoteTexts.Code(link);
            _codeBox.Width = _codeBox.Height = size;
            _code.Data = Geometry.Parse(shape);
            _drawn = link;
        }
        if (!_remote.IsOn)
            return;
        _codeLine.Text = RemoteTexts.CodeLine(_remote, DateTimeOffset.UtcNow);
        string listed = string.Join("|", _remote.Phones.Select(phone => RemoteTexts.PhoneLine(_remote, phone)));
        if (listed == _listed)
            return;
        _listed = listed;
        _phones.Children.Clear();
        foreach (RemotePhone phone in _remote.Phones)
        {
            Button remove = Make(RemoteTexts.Remove, () => _remote.Remove(phone));
            (remove.Height, remove.FontSize) = (26, 11);
            AutomationProperties.SetName(remove, $"{RemoteTexts.Remove} {phone.Name}");
            DockPanel.SetDock(remove, Dock.Right);
            _phones.Children.Add(new DockPanel { Children = { remove, new TextBlock { Text = RemoteTexts.PhoneLine(_remote, phone), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center } } });
        }
    }
}
