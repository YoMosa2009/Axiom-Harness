using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Malx_AI.Remote;

namespace Malx_AI
{
    /// <summary>Turns the Remote Control on, shows the code to scan and who is connected. Closing it leaves the Remote Control on.</summary>
    public partial class RemoteControlWindow : Window
    {
        private readonly RemoteControl _remote;
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
        private string? _drawn;
        private bool _filling;

        internal RemoteControlWindow(RemoteControl remote)
        {
            InitializeComponent();
            WindowTitleBarTheme.Apply(this);
            _remote = remote;
            ScanText.Text = RemoteTexts.Scan;
            TrustText.Text = RemoteTexts.Trust + (RemoteTexts.Firewall is { } firewall ? " " + firewall : string.Empty);
            NewCodeButton.Content = RemoteTexts.AnotherPhone;
            OffButton.Content = RemoteTexts.TurnOff;

            IReadOnlyList<RemoteNetwork> networks = RemoteNetworks.Find();
            _filling = true;
            foreach (RemoteNetwork network in networks)
                Networks.Items.Add(network);
            Networks.SelectedItem = networks.FirstOrDefault(network => remote.Address.StartsWith($"http://{network.Address}:", StringComparison.Ordinal)) ?? networks.FirstOrDefault();
            NetworkPart.Visibility = networks.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _filling = false;

            _remote.Changed += RemoteChanged;
            _clock.Tick += (_, _) => Draw();
            _clock.Start();
            Closed += (_, _) =>
            {
                _clock.Stop();
                _remote.Changed -= RemoteChanged;
            };
            if (!_remote.IsOn)
                TurnOn();
            Draw();
        }

        private void RemoteChanged() => Dispatcher.InvokeAsync(Draw);

        private void TurnOn()
        {
            if (Networks.SelectedItem is not RemoteNetwork network)
            {
                ShowProblem(RemoteTexts.NoNetwork);
                return;
            }
            try
            {
                _remote.Start(network.Address);
            }
            catch (SocketException ex)
            {
                ShowProblem("Remote Control could not start: " + ex.Message);
            }
        }

        private void ShowProblem(string text)
        {
            Problem.Text = text;
            Problem.Visibility = Visibility.Visible;
            CodeLine.Visibility = Visibility.Collapsed;
            OffButton.IsEnabled = NewCodeButton.IsEnabled = false;
        }

        private void Draw()
        {
            string? link = _remote.Link;
            CodePart.Visibility = link != null ? Visibility.Visible : Visibility.Collapsed;
            if (link != null && link != _drawn)
            {
                (string shape, int size) = RemoteTexts.Code(link);
                CodeBox.Width = CodeBox.Height = size;
                Code.Data = Geometry.Parse(shape);
                _drawn = link;
            }
            if (!_remote.IsOn)
                return;
            CodeLine.Text = RemoteTexts.CodeLine(_remote, DateTimeOffset.UtcNow);
            string phones = string.Join("|", _remote.Phones.Select(phone => RemoteTexts.PhoneLine(_remote, phone)));
            if (phones == PhoneList.Tag as string)
                return;
            PhoneList.Tag = phones;
            PhoneList.Children.Clear();
            foreach (RemotePhone phone in _remote.Phones)
            {
                var remove = new Button { Content = RemoteTexts.Remove, Height = 26, Padding = new Thickness(10, 0, 10, 0), FontSize = 11, Style = (Style)FindResource("SubtleButtonStyle") };
                System.Windows.Automation.AutomationProperties.SetName(remove, $"{RemoteTexts.Remove} {phone.Name}");
                remove.Click += (_, _) => _remote.Remove(phone);
                DockPanel.SetDock(remove, Dock.Right);
                PhoneList.Children.Add(new DockPanel { Margin = new Thickness(0, 3, 0, 3), Children = { remove, new TextBlock { Text = RemoteTexts.PhoneLine(_remote, phone), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center } } });
            }
        }

        private void Networks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_filling)
                return;
            // Another network is another server: phones scan again.
            _remote.Stop();
            Problem.Visibility = Visibility.Collapsed;
            CodeLine.Visibility = Visibility.Visible;
            OffButton.IsEnabled = NewCodeButton.IsEnabled = true;
            TurnOn();
            Draw();
        }

        private void NewCode_Click(object sender, RoutedEventArgs e) => _remote.NewCode();

        private void Off_Click(object sender, RoutedEventArgs e)
        {
            _remote.Stop();
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }
    }
}
