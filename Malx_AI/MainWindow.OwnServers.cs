using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Malx_AI.Mcp;

namespace Malx_AI
{
    /// <summary>The user's own MCP servers, on the Connectors page. Follows OwnServersSection of the Mac and Linux app.</summary>
    public partial class MainWindow
    {
        private OwnMcpServers? _ownServers;
        private StackPanel? _ownServerList;
        private StackPanel? _ownServerForm;
        private Button? _ownServerAdd;

        private void InitializeOwnServers()
        {
            try
            {
                var store = new McpSecureStore(_database, "mcp_own_servers");
                _ownServers = new OwnMcpServers(Path.Combine(AppDataPaths.Root, "own_mcp_servers.json"), store.Load, store.Save, persistentKeys: true);
                BuildOwnServersPage();
                _ownServers.Changed += () => Dispatcher.InvokeAsync(ShowOwnServers);
                OwnMcpServers found = _ownServers;
                _ = Task.Run(found.ReadSignIns);
            }
            catch (Exception ex)
            {
                _ = BackendLogService.LogErrorAsync("MainWindow.InitializeOwnServers", ex);
            }
        }

        /// <summary>Asks before a tool of the user's own server runs.</summary>
        private Task<bool> ConfirmOwnToolAsync(string question) => Dispatcher.InvokeAsync(() => AxiomDialog.Show(
            this, question + "\n\nAllow it?", "Allow this action?",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes).Task;

        private void BuildOwnServersPage()
        {
            _ownServerList = new StackPanel();
            _ownServerForm = new StackPanel { Visibility = Visibility.Collapsed };
            _ownServerAdd = OwnButton("Add a server", "Add your own server", () => EditOwnServer(null));
            OwnServersPanel.Children.Clear();
            OwnServersPanel.Children.Add(OwnHeading("Your own servers", new Thickness(0, 16, 0, 4)));
            OwnServersPanel.Children.Add(OwnNote(OwnServerTexts.Intro, new Thickness(0, 0, 0, 10)));
            OwnServersPanel.Children.Add(_ownServerList);
            OwnServersPanel.Children.Add(_ownServerAdd);
            OwnServersPanel.Children.Add(_ownServerForm);
            ShowOwnServers();
        }

        private void ShowOwnServers()
        {
            if (_ownServers == null || _ownServerList == null)
                return;
            _ownServerList.Children.Clear();
            foreach (OwnServer server in _ownServers.Servers)
                _ownServerList.Children.Add(OwnServerCard(server));
        }

        private Border OwnServerCard(OwnServer server)
        {
            OwnMcpServers servers = _ownServers!;
            OwnServerStatus status = servers.Status(server.Id);
            var panel = new StackPanel();
            panel.Children.Add(OwnHeading(server.Name, new Thickness(0, 0, 0, 4)));
            panel.Children.Add(OwnNote(OwnServerTexts.Kind(server), new Thickness(0)));
            TextBlock state = OwnNote(status.Message, new Thickness(0, 4, 0, 0));
            if (status.State == OwnServerState.Ready)
                state.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryAccentBrush");
            panel.Children.Add(state);
            if (status.Tools.Count > 0)
                panel.Children.Add(OwnNote("Tools: " + string.Join(", ", status.Tools.Select(tool => OwnMcpServers.Clean(tool, 80))), new Thickness(0, 4, 0, 0)));

            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (status.SigningIn)
                buttons.Children.Add(OwnButton("Cancel sign-in", "Cancel the sign-in for " + server.Name, () => servers.CancelSignIn(server.Id)));
            else if (status.SignedIn)
                buttons.Children.Add(OwnButton("Sign out", "Sign out of " + server.Name, () => _ = Task.Run(() => servers.SignOut(server.Id))));
            else if (status.SignInHost.Length > 0)
                buttons.Children.Add(OwnButton(OwnServerTexts.SignInButton(status.SignInHost), OwnServerTexts.SignInButton(status.SignInHost) + " for " + server.Name,
                    () => _ = SignInOwnServerAsync(server.Id, status.SignInHost)));
            buttons.Children.Add(OwnButton("Test", "Test " + server.Name, () => _ = Task.Run(() => servers.TestAsync(server.Id, default))));
            buttons.Children.Add(OwnButton(server.Enabled ? "Turn off" : "Turn on", (server.Enabled ? "Turn off " : "Turn on ") + server.Name,
                () => servers.SetEnabled(server.Id, !server.Enabled)));
            buttons.Children.Add(OwnButton("Edit", "Edit " + server.Name, () => EditOwnServer(server)));
            buttons.Children.Add(OwnButton("Remove", "Remove " + server.Name, () => _ = RemoveOwnServerAsync(server)));
            panel.Children.Add(buttons);
            return OwnCard(panel);
        }

        private async Task SignInOwnServerAsync(string id, string host)
        {
            OwnMcpServers servers = _ownServers!;
            string? wrong = await Task.Run(() => servers.SignInAsync(id, host, default));
            if (wrong != null)
                AxiomDialog.Show(this, wrong, OwnServerTexts.SignInFailed, MessageBoxButton.OK, MessageBoxImage.Information);
            else
                await Task.Run(() => servers.TestAsync(id, default));
        }

        private async Task RemoveOwnServerAsync(OwnServer server)
        {
            if (AxiomDialog.Show(this, $"Remove “{server.Name}” and its saved keys?", "Remove server",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            CloseOwnServerForm();
            OwnMcpServers servers = _ownServers!;
            await Task.Run(() => servers.Remove(server.Id));
        }

        private void CloseOwnServerForm()
        {
            _ownServerForm!.Children.Clear();
            _ownServerForm.Visibility = Visibility.Collapsed;
            _ownServerAdd!.Visibility = Visibility.Visible;
        }

        /// <summary>The form for a new server, or for <paramref name="existing"/>.</summary>
        private void EditOwnServer(OwnServer? existing)
        {
            OwnMcpServers servers = _ownServers!;
            CloseOwnServerForm();
            _ownServerAdd!.Visibility = Visibility.Collapsed;
            _ownServerForm!.Visibility = Visibility.Visible;

            TextBox name = OwnField("Server name", existing?.Name);
            var local = new RadioButton { Content = "A program on this computer", GroupName = "own-server", IsChecked = existing?.Web != true, Margin = new Thickness(0, 8, 0, 0) };
            var web = new RadioButton { Content = "A web address", GroupName = "own-server", IsChecked = existing?.Web == true, Margin = new Thickness(0, 4, 0, 0) };
            local.SetResourceReference(Control.ForegroundProperty, "NotebookTextBrush");
            web.SetResourceReference(Control.ForegroundProperty, "NotebookTextBrush");
            TextBox command = OwnField("Program", existing?.Command);
            command.ToolTip = "For example npx, uvx or a full path";
            TextBox arguments = OwnField("Arguments, one per line", existing == null ? null : string.Join(Environment.NewLine, existing.Arguments));
            arguments.AcceptsReturn = true;
            arguments.MinHeight = 70;
            TextBox url = OwnField("Server address", existing?.Url);
            url.ToolTip = "For example https://example.com/mcp";
            TextBox clientId = OwnField("Client ID", existing?.ClientId);

            var rows = new StackPanel();
            var keys = new List<(TextBox Name, PasswordBox Value)>();
            IReadOnlyList<string> saved = [];
            void AddKey(string keyName)
            {
                TextBox key = OwnField("Key name", keyName);
                var value = new PasswordBox { Height = 32, Padding = new Thickness(8, 6, 8, 6), BorderThickness = new Thickness(1) };
                value.SetResourceReference(Control.BackgroundProperty, "NotebookSurfaceBrush");
                value.SetResourceReference(Control.ForegroundProperty, "NotebookTextBrush");
                value.SetResourceReference(Control.BorderBrushProperty, "NotebookBorderBrush");
                bool kept = saved.Contains(keyName);
                AutomationProperties.SetName(value, kept ? "Key value, saved. Leave empty to keep it." : "Key value");
                var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                key.Margin = value.Margin = new Thickness(0, 0, 8, 0);
                TextBlock note = OwnNote(kept ? "saved" : string.Empty, new Thickness(0, 0, 8, 0));
                note.VerticalAlignment = VerticalAlignment.Center;
                var entry = (key, value);
                Button remove = OwnButton("Remove", "Remove this key", () =>
                {
                    keys.Remove(entry);
                    rows.Children.Remove(row);
                });
                Grid.SetColumn(value, 1);
                Grid.SetColumn(note, 2);
                Grid.SetColumn(remove, 3);
                row.Children.Add(key);
                row.Children.Add(value);
                row.Children.Add(note);
                row.Children.Add(remove);
                keys.Add(entry);
                rows.Children.Add(row);
            }

            TextBlock keysTitle = OwnHeading(string.Empty, new Thickness(0, 10, 0, 2));
            TextBlock warning = OwnNote(OwnServerTexts.ProgramWarning, new Thickness(0, 10, 0, 4));
            var preview = new TextBox
            {
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono,Consolas"), FontSize = 12,
                Padding = new Thickness(8, 6, 8, 6),
            };
            AutomationProperties.SetName(preview, "The command that will run");
            TextBlock error = OwnNote(string.Empty, new Thickness(0, 8, 0, 0));
            error.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);

            var programPart = new StackPanel();
            programPart.Children.Add(OwnNote("Program", new Thickness(0, 8, 0, 2)));
            programPart.Children.Add(command);
            programPart.Children.Add(OwnNote("Arguments, one per line", new Thickness(0, 8, 0, 2)));
            programPart.Children.Add(arguments);
            var webPart = new StackPanel();
            webPart.Children.Add(OwnNote("Address", new Thickness(0, 8, 0, 2)));
            webPart.Children.Add(url);
            webPart.Children.Add(OwnNote(OwnServerTexts.ClientIdNote, new Thickness(0, 8, 0, 2)));
            webPart.Children.Add(clientId);

            void Update()
            {
                bool isWeb = web.IsChecked == true;
                programPart.Visibility = isWeb ? Visibility.Collapsed : Visibility.Visible;
                webPart.Visibility = isWeb ? Visibility.Visible : Visibility.Collapsed;
                keysTitle.Text = isWeb ? "Headers, for example Authorization" : "Environment values, for example API keys";
                string program = command.Text.Trim();
                warning.Visibility = preview.Visibility = !isWeb && program.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                preview.Text = OwnServerTexts.CommandLine(program, OwnServerTexts.Lines(arguments.Text));
            }
            local.Checked += (_, _) => Update();
            web.Checked += (_, _) => Update();
            command.TextChanged += (_, _) => Update();
            arguments.TextChanged += (_, _) => Update();

            Button save = null!;
            save = OwnButton("Save", "Save the server", () => _ = SaveAsync());
            save.SetResourceReference(FrameworkElement.StyleProperty, "PremiumButtonStyle");
            save.SetResourceReference(Control.BackgroundProperty, "PrimaryAccentBrush");
            async Task SaveAsync()
            {
                var server = new OwnServer
                {
                    Id = existing?.Id ?? string.Empty,
                    Name = name.Text,
                    Web = web.IsChecked == true,
                    Command = command.Text,
                    Arguments = OwnServerTexts.Lines(arguments.Text),
                    Url = url.Text,
                    ClientId = clientId.Text,
                    Enabled = existing?.Enabled ?? true,
                };
                var values = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach ((TextBox key, PasswordBox value) in keys)
                {
                    string keyName = key.Text.Trim();
                    if (keyName.Length == 0)
                        continue;
                    server.KeyNames.Add(keyName);
                    values[keyName] = value.Password;
                }
                save.IsEnabled = false;
                string? wrong = await Task.Run(() => servers.Save(server, values));
                save.IsEnabled = true;
                if (wrong == null)
                {
                    CloseOwnServerForm();
                    return;
                }
                error.Text = wrong;
                error.Visibility = Visibility.Visible;
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(save);
            buttons.Children.Add(OwnButton("Cancel", "Cancel", CloseOwnServerForm));

            Button addKey = OwnButton("Add a key", "Add a key", () => AddKey(string.Empty));
            addKey.Margin = new Thickness(0, 6, 0, 0);

            var panel = new StackPanel();
            panel.Children.Add(OwnHeading(existing == null ? "Add a server" : "Edit " + existing.Name, new Thickness(0, 0, 0, 4)));
            foreach (UIElement part in new UIElement[]
            {
                OwnNote("Name", new Thickness(0, 4, 0, 2)), name, local, web, programPart, webPart, keysTitle,
                OwnNote(OwnServerTexts.KeysNote, new Thickness(0, 0, 0, 2)), rows, addKey, warning, preview, error, buttons,
            })
                panel.Children.Add(part);
            _ownServerForm.Children.Add(OwnCard(panel));
            Update();

            if (existing != null)
            {
                saved = servers.SavedKeys(existing.Id);
                foreach (string keyName in existing.KeyNames)
                    AddKey(keyName);
            }
        }

        private static Border OwnCard(UIElement child)
        {
            var card = new Border
            {
                Child = child, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 10),
            };
            card.SetResourceReference(Border.BackgroundProperty, "NotebookBackgroundBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "NotebookBorderBrush");
            return card;
        }

        private static TextBlock OwnHeading(string text, Thickness margin)
        {
            var block = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = margin };
            block.SetResourceReference(TextBlock.ForegroundProperty, "NotebookTextBrush");
            return block;
        }

        private static TextBlock OwnNote(string text, Thickness margin)
        {
            var block = new TextBlock { Text = text, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = margin };
            block.SetResourceReference(TextBlock.ForegroundProperty, "DarkSecondaryBrush");
            return block;
        }

        private static TextBox OwnField(string accessibleName, string? value)
        {
            var box = new TextBox { Text = value ?? string.Empty, MinHeight = 32, Padding = new Thickness(8, 6, 8, 6) };
            AutomationProperties.SetName(box, accessibleName);
            return box;
        }

        private static Button OwnButton(string content, string accessibleName, Action run)
        {
            var button = new Button
            {
                Content = content, Height = 30, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(10, 0, 10, 0), HorizontalAlignment = HorizontalAlignment.Left,
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "SubtleButtonStyle");
            AutomationProperties.SetName(button, accessibleName);
            button.Click += (_, _) => run();
            return button;
        }
    }
}
