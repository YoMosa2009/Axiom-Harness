using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Malx_AI;
using Malx_AI.Mcp;

namespace Axiom.Desktop.Views;

/// <summary>The user's own MCP servers, on the Connectors page. Follows MainWindow.OwnServers.cs of the Windows app.</summary>
internal sealed class OwnServersSection : StackPanel
{
    private readonly AppSession _session;
    private readonly StackPanel _list = new();
    private readonly StackPanel _form = new() { IsVisible = false };
    private readonly Button _add;

    public OwnServersSection(AppSession session)
    {
        _session = session;
        _add = Command("Add a server", "Add your own server", () => Edit(null));
        Children.Add(Text("Your own servers", "label", new(0, 16, 0, 4)));
        Children.Add(Text(OwnServerTexts.Intro, "note", new(0, 0, 0, 10)));
        Children.Add(_list);
        Children.Add(_add);
        Children.Add(_form);
        Servers.Changed += () => Dispatcher.UIThread.Post(Show);
        Show();
        OwnMcpServers servers = Servers;
        _ = Task.Run(servers.ReadSignIns);
    }

    private OwnMcpServers Servers => _session.OwnServers;

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    private void Show()
    {
        _list.Children.Clear();
        _list.Children.AddRange(Servers.Servers.Select(Card));
    }

    private Control Card(OwnServer server)
    {
        OwnServerStatus status = Servers.Status(server.Id);
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Heading(server.Name));
        panel.Children.Add(Text(OwnServerTexts.Kind(server), "note"));
        TextBlock state = Text(status.Message, "note");
        state.Classes.Add("state");
        state.Classes.Set("on", status.State == OwnServerState.Ready);
        panel.Children.Add(state);
        if (status.Tools.Count > 0)
            panel.Children.Add(Text("Tools: " + string.Join(", ", status.Tools.Select(tool => OwnMcpServers.Clean(tool, 80))), "note"));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 6, 0, 0) };
        if (status.SigningIn)
            buttons.Children.Add(Command("Cancel sign-in", "Cancel the sign-in for " + server.Name, () => Servers.CancelSignIn(server.Id)));
        else if (status.SignedIn)
            buttons.Children.Add(Command("Sign out", "Sign out of " + server.Name, () => _ = Task.Run(() => Servers.SignOut(server.Id))));
        else if (status.SignInHost.Length > 0)
            buttons.Children.Add(Command(OwnServerTexts.SignInButton(status.SignInHost), OwnServerTexts.SignInButton(status.SignInHost) + " for " + server.Name,
                () => _ = SignInAsync(server.Id, status.SignInHost)));
        buttons.Children.Add(Command("Test", "Test " + server.Name, () => _ = Task.Run(() => Servers.TestAsync(server.Id, default))));
        buttons.Children.Add(Command(server.Enabled ? "Turn off" : "Turn on", (server.Enabled ? "Turn off " : "Turn on ") + server.Name,
            () => Servers.SetEnabled(server.Id, !server.Enabled)));
        buttons.Children.Add(Command("Edit", "Edit " + server.Name, () => Edit(server)));
        buttons.Children.Add(Command("Remove", "Remove " + server.Name, () => _ = RemoveAsync(server)));
        panel.Children.Add(buttons);
        return new Border { Classes = { "card", "service" }, Child = panel };
    }

    private async Task SignInAsync(string id, string host)
    {
        string? wrong = await Task.Run(() => Servers.SignInAsync(id, host, default));
        if (wrong != null)
        {
            await PromptWindow.TellAsync(Owner, OwnServerTexts.SignInFailed, wrong);
            return;
        }
        await ReportKeyStoreAsync("The sign-in could not be saved, so you will have to sign in again after Yardcat closes.");
        await Task.Run(() => Servers.TestAsync(id, default));
    }

    private async Task RemoveAsync(OwnServer server)
    {
        if (!await PromptWindow.ConfirmAsync(Owner, "Remove server", $"Remove “{server.Name}” and its saved keys?", "Remove"))
            return;
        CloseForm();
        await Task.Run(() => Servers.Remove(server.Id));
        await ReportKeyStoreAsync("The saved keys could not be removed.");
    }

    private void CloseForm()
    {
        _form.Children.Clear();
        _form.IsVisible = false;
        _add.IsVisible = true;
    }

    /// <summary>The form for a new server, or for <paramref name="existing"/>.</summary>
    private void Edit(OwnServer? existing)
    {
        CloseForm();
        _add.IsVisible = false;
        _form.IsVisible = true;

        TextBox name = Field("Server name", existing?.Name);
        var local = new RadioButton { Content = "A program on this computer", GroupName = "own-server", IsChecked = existing?.Web != true };
        var web = new RadioButton { Content = "A web address", GroupName = "own-server", IsChecked = existing?.Web == true };
        TextBox command = Field("Program", existing?.Command);
        command.PlaceholderText = "For example npx, uvx or a full path";
        TextBox arguments = Field("Arguments, one per line", existing == null ? null : string.Join("\n", existing.Arguments));
        arguments.AcceptsReturn = true;
        arguments.MinHeight = 70;
        TextBox url = Field("Server address", existing?.Url);
        url.PlaceholderText = "https://example.com/mcp";
        TextBox clientId = Field("Client ID", existing?.ClientId);

        var rows = new StackPanel { Spacing = 6 };
        var keys = new List<(TextBox Name, TextBox Value)>();
        IReadOnlyList<string> saved = [];
        void AddKey(string keyName)
        {
            TextBox key = Field("Key name", keyName);
            TextBox value = Field("Key value", null);
            value.PasswordChar = '•';
            value.PlaceholderText = saved.Contains(keyName) ? "saved" : "value";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2*,Auto") };
            key.PlaceholderText = "name";
            key.Margin = new(0, 0, 8, 0);
            value.Margin = new(0, 0, 8, 0);
            Grid.SetColumn(value, 1);
            var entry = (key, value);
            Button remove = Command("Remove", "Remove this key", () =>
            {
                keys.Remove(entry);
                rows.Children.Remove(row);
            });
            Grid.SetColumn(remove, 2);
            row.Children.AddRange([key, value, remove]);
            keys.Add(entry);
            rows.Children.Add(row);
        }

        TextBlock keysTitle = Text(string.Empty, "label", new(0, 8, 0, 2));
        TextBlock warning = Text(OwnServerTexts.ProgramWarning, "note", new(0, 8, 0, 4));
        var preview = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 12 };
        AutomationProperties.SetName(preview, "The command that will run");
        TextBlock error = Text(string.Empty, "note", new(0, 6, 0, 0));
        error.IsVisible = false;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);

        var programPart = new StackPanel { Spacing = 2 };
        programPart.Children.AddRange([Label("Program"), command, Label("Arguments, one per line"), arguments]);
        var webPart = new StackPanel { Spacing = 2 };
        webPart.Children.AddRange([Label("Address"), url, Label(OwnServerTexts.ClientIdNote), clientId]);

        void Update()
        {
            bool isWeb = web.IsChecked == true;
            programPart.IsVisible = !isWeb;
            webPart.IsVisible = isWeb;
            keysTitle.Text = isWeb ? "Headers, for example Authorization" : "Environment values, for example API keys";
            string program = command.Text?.Trim() ?? string.Empty;
            warning.IsVisible = preview.IsVisible = !isWeb && program.Length > 0;
            preview.Text = OwnServerTexts.CommandLine(program, OwnServerTexts.Lines(arguments.Text));
        }
        local.IsCheckedChanged += (_, _) => Update();
        command.TextChanged += (_, _) => Update();
        arguments.TextChanged += (_, _) => Update();

        Button save = null!;
        save = Command("Save", "Save the server", () => _ = SaveAsync());
        save.Theme = ButtonTheme("PremiumButton");
        async Task SaveAsync()
        {
            var server = new OwnServer
            {
                Id = existing?.Id ?? string.Empty,
                Name = name.Text ?? string.Empty,
                Web = web.IsChecked == true,
                Command = command.Text ?? string.Empty,
                Arguments = OwnServerTexts.Lines(arguments.Text),
                Url = url.Text ?? string.Empty,
                ClientId = clientId.Text ?? string.Empty,
                Enabled = existing?.Enabled ?? true,
            };
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach ((TextBox key, TextBox value) in keys)
            {
                string keyName = key.Text?.Trim() ?? string.Empty;
                if (keyName.Length == 0)
                    continue;
                server.KeyNames.Add(keyName);
                values[keyName] = value.Text;
            }
            save.IsEnabled = false;
            string? wrong = await Task.Run(() => Servers.Save(server, values));
            save.IsEnabled = true;
            if (wrong != null)
            {
                error.Text = wrong;
                error.IsVisible = true;
                return;
            }
            CloseForm();
            await ReportKeyStoreAsync("The keys could not be saved, so the server will not start after Yardcat closes.");
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 10, 0, 0) };
        buttons.Children.AddRange([save, Command("Cancel", "Cancel", CloseForm)]);

        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(Heading(existing == null ? "Add a server" : "Edit " + existing.Name));
        panel.Children.AddRange([Label("Name"), name, local, web, programPart, webPart, keysTitle, Text(OwnServerTexts.KeysNote, "note", new(0, 0, 0, 4)), rows]);
        Button addKey = Command("Add a key", "Add a key", () => AddKey(string.Empty));
        addKey.Margin = new(0, 6, 0, 0);
        panel.Children.AddRange([addKey, warning, preview, error, buttons]);
        _form.Children.Add(new Border { Classes = { "card", "service" }, Child = panel });
        Update();

        if (existing != null)
        {
            // Off the UI thread: a locked key store asks to be unlocked first.
            _ = Task.Run(() => Servers.SavedKeys(existing.Id)).ContinueWith(found =>
            {
                saved = found.IsCompletedSuccessfully ? found.Result : [];
                foreach (string keyName in existing.KeyNames)
                    AddKey(keyName);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private async Task ReportKeyStoreAsync(string problem)
    {
        if (!await _session.OwnServerStore.Pending)
            await PromptWindow.TellAsync(Owner, "Your own servers", problem + "\n\n" + _session.OwnServerStore.Status);
    }

    private static TextBlock Text(string text, string kind, Thickness margin = default) =>
        new() { Text = text, Classes = { kind }, Margin = margin, TextWrapping = TextWrapping.Wrap };

    /// <summary>A card's name, in the colour of the other services' names.</summary>
    private static TextBlock Heading(string text)
    {
        TextBlock heading = Text(text, "value");
        heading[!TextBlock.ForegroundProperty] = heading.GetResourceObservable("NotebookTextBrush").ToBinding();
        return heading;
    }

    private static TextBlock Label(string text) => Text(text, "note", new(0, 6, 0, 0));

    private static TextBox Field(string accessibleName, string? value)
    {
        var box = new TextBox { Text = value ?? string.Empty };
        AutomationProperties.SetName(box, accessibleName);
        return box;
    }

    private static ControlTheme? ButtonTheme(string key) =>
        Application.Current!.TryFindResource(key, out object? found) ? found as ControlTheme : null;

    private Button Command(string content, string accessibleName, Action run)
    {
        var button = new Button { Content = content, Theme = ButtonTheme("SubtleButton"), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(button, accessibleName);
        button.Click += (_, _) => run();
        return button;
    }
}
