namespace Watch.Desktop;

internal sealed class SettingsWindow : WatchWindow
{
    public SettingsWindow(WatchApp app) : base(app)
    {
        var ui = app.Palette;
        Title = "WATCH Settings";
        Width = 455;
        Height = 535;
        MinWidth = 420;
        MinHeight = 410;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Ui.Add(panel, ui.Text("Settings", 24, bold: true), 0, 0, 0, 13);
        var connections = Ui.Horizontal();
        Ui.Add(connections, ui.Button("Connect Phone", () => Open(new PhoneWindow(app)), "phone"), 0, 0, 8);
        connections.Children.Add(ui.Button("Connect Browser", () => Open(new BrowserSetupWindow(app)), "globe"));
        panel.Children.Add(connections);
        panel.Children.Add(ui.Divider(14, 13));
        var shortcut = ui.Input("Add Watch shortcut", app.Preferences.OpenShortcut);
        var shortcutStatus = ui.Text(app.ShortcutStatus ?? "", 12, ui.Failure, wrap: true);
        panel.Children.Add(ui.Field("Add Watch shortcut", shortcut));
        Ui.Add(panel, shortcutStatus, 0, 0, 0, 7);
        var launcher = ui.Check("Keep shortcut available after Exit", !app.IsolatedProfile && Native.LauncherEnabled());
        launcher.IsEnabled = !app.IsolatedProfile;
        panel.Children.Add(launcher);
        Ui.Add(panel, ui.Text("Starts a shortcut listener when you sign in to Windows.", 11, ui.Muted, wrap: true), 20, 0, 0, 9);
        var theme = ui.Combo("Appearance", new[] { "System", "Light", "Dark" }, app.Preferences.Theme);
        panel.Children.Add(ui.Field("Appearance", theme));
        var overlay = ui.Check("Show WATCH overlay", app.Preferences.ShowIsland);
        var startup = ui.Check("Launch on startup", !app.IsolatedProfile && Native.StartupEnabled());
        startup.IsEnabled = !app.IsolatedProfile;
        var sound = ui.Check("Notification sound", app.NotificationPreferences.Enabled.HasFlag(Channel.Sound));
        panel.Children.Add(overlay);
        panel.Children.Add(startup);
        panel.Children.Add(sound);
        var advanced = new Expander { Header = ui.Text("Advanced", 12, ui.Muted), Margin = new Thickness(0, 8, 0, 0) };
        var topmost = ui.Check("Keep overlay on top", app.Preferences.Topmost);
        var glass = ui.Check("Use glass effects", app.Preferences.Glass);
        advanced.Content = new StackPanel { Children = { topmost, glass } };
        panel.Children.Add(advanced);
        panel.Children.Add(ui.Divider(12, 8));
        var privacy = Ui.Horizontal();
        Ui.Add(privacy, ui.Button("Privacy", () => MessageBox.Show(this,
            "WATCH processes selected content locally. Browser site access is requested one site at a time. " +
            "Phone alerts share only the details you enable. Connection credentials use Windows encryption.", "WATCH privacy"), ghost: true), 0, 0, 5);
        privacy.Children.Add(ui.Button("Clear history", () =>
        {
            if (MessageBox.Show(this, "Clear all notification history?", "WATCH", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            app.Store.ClearNotificationHistory();
            app.Refresh();
        }, ghost: true));
        panel.Children.Add(privacy);
        Content = Ui.Scroll(panel);

        theme.SelectionChanged += (_, _) => app.SavePreferences(app.Preferences with { Theme = (string)theme.SelectedItem });
        overlay.Click += (_, _) => app.SavePreferences(app.Preferences with { ShowIsland = overlay.IsChecked == true });
        topmost.Click += (_, _) => app.SavePreferences(app.Preferences with { Topmost = topmost.IsChecked == true });
        glass.Click += (_, _) => app.SavePreferences(app.Preferences with { Glass = glass.IsChecked == true });
        startup.Click += (_, _) =>
        {
            try { Native.SetStartup(startup.IsChecked == true); }
            catch (Exception)
            {
                startup.IsChecked = Native.StartupEnabled();
                shortcutStatus.Text = "WATCH could not update Windows startup.";
            }
        };
        sound.Click += (_, _) =>
        {
            var settings = app.NotificationPreferences;
            app.SaveNotificationPreferences(settings with { Enabled = With(settings.Enabled, Channel.Sound, sound.IsChecked == true) });
        };
        launcher.Click += async (_, _) =>
        {
            launcher.IsEnabled = false;
            await app.ConfigureShortcuts(launcher.IsChecked == true);
            launcher.IsChecked = Native.LauncherEnabled();
            launcher.IsEnabled = true;
        };
        void UpdateShortcutStatus() => shortcutStatus.Text = app.ShortcutStatus ?? "";
        app.ShortcutChanged += UpdateShortcutStatus;
        Closed += (_, _) => app.ShortcutChanged -= UpdateShortcutStatus;
        shortcut.LostKeyboardFocus += (_, _) => ApplyShortcut();
        shortcut.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { ApplyShortcut(); e.Handled = true; }
        };

        void ApplyShortcut()
        {
            var text = shortcut.Text.Trim();
            if (!Native.ValidHotkey(text))
            {
                shortcutStatus.Text = "Enter a shortcut such as Ctrl+Shift+W.";
                return;
            }
            if (text != app.Preferences.OpenShortcut) app.SavePreferences(app.Preferences with { OpenShortcut = text });
            shortcutStatus.Text = app.ShortcutStatus ?? "";
        }

        void Open(Window window)
        {
            window.Owner = this;
            window.ShowDialog();
        }
    }

    internal static Channel With(Channel current, Channel flag, bool enabled) => enabled ? current | flag : current & ~flag;
}

internal sealed class BrowserSetupWindow : WatchWindow
{
    public BrowserSetupWindow(WatchApp app) : base(app)
    {
        var ui = app.Palette;
        Title = "Connect Browser";
        Width = 460;
        Height = 415;
        MinWidth = 425;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(21) };
        Ui.Add(panel, ui.Text("Connect Browser", 24, bold: true), 0, 0, 0, 13);
        var status = ui.Text(Connection(), 13, app.Browser.Connected > 0 ? ui.Success : ui.Muted, wrap: true);
        panel.Children.Add(status);
        panel.Children.Add(ui.Divider(10, 13));
        foreach (var line in new[]
        {
            "1. Register the local WATCH connection.",
            "2. In Chrome or Edge, open chrome://extensions or edge://extensions. Enable Developer mode, choose Load unpacked, and select this folder.",
            "3. Pick tabs in WATCH. If the site needs access, open the WATCH extension and choose Allow for that site."
        })
            Ui.Add(panel, ui.Text(line, 13, ui.Ink, wrap: true), 0, 0, 0, 9);
        var folder = ui.Input("Extension folder", app.ExtensionFolder);
        folder.IsReadOnly = true;
        panel.Children.Add(ui.Field("Extension folder", folder));
        var feedback = ui.Text("", 12, ui.Muted, wrap: true);
        panel.Children.Add(feedback);
        var actions = Ui.Horizontal();
        var register = ui.Button("Register connection", () =>
        {
            try { app.ConnectBrowser(); feedback.Text = "Registered. Load the extension in your browser."; }
            catch (Exception error)
            { feedback.Text = error is SourceException ? error.Message : "WATCH could not register the browser connection."; }
        }, primary: true);
        register.IsEnabled = !app.IsolatedProfile;
        Ui.Add(actions, register, 0, 0, 8);
        actions.Children.Add(ui.Button("Open folder", () => app.OpenSource(app.ExtensionFolder, SourceKind.Folder), "folder", ghost: true));
        Ui.Add(panel, actions, 0, 10);
        Content = Ui.Scroll(panel);
        void Update() => Dispatcher.InvokeAsync(() =>
        {
            status.Text = Connection();
            status.Foreground = app.Browser.Connected > 0 ? ui.Success : ui.Muted;
        });
        app.Browser.Changed += Update;
        Closed += (_, _) => app.Browser.Changed -= Update;
        string Connection() => app.Browser.Connected > 0 ? "Browser connected" : "Browser disconnected";
    }
}

internal sealed class PhoneWindow : WatchWindow
{
    private readonly WatchApp app;
    private readonly Ui ui;
    private readonly ComboBox provider;
    private readonly TextBox server;
    private readonly TextBox topic;
    private readonly PasswordBox token;
    private readonly PasswordBox chat;
    private readonly CheckBox names;
    private readonly CheckBox links;
    private readonly StackPanel fields = new();
    private readonly TextBlock feedback;
    private readonly Button test;
    private readonly Button pause;

    public PhoneWindow(WatchApp app) : base(app)
    {
        this.app = app;
        ui = app.Palette;
        var settings = app.NotificationPreferences;
        Title = "Connect Phone";
        Width = 465;
        Height = 520;
        MinWidth = 420;
        MinHeight = 450;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Ui.Add(panel, ui.Text("Connect Phone", 24, bold: true), 0, 0, 0, 15);
        provider = ui.Combo("Phone service", new[] { "ntfy", "Telegram" }, settings.Enabled.HasFlag(Channel.Telegram) ? "Telegram" : "ntfy");
        panel.Children.Add(ui.Field("Service", provider));
        panel.Children.Add(fields);
        server = ui.Input("ntfy server", settings.NtfyServer);
        topic = ui.Input("Private topic", settings.NtfyTopic);
        token = ui.Password("Access token or bot token");
        chat = ui.Password("Telegram numeric chat ID");
        names = ui.Check("Include source names", settings.ShareNames);
        links = ui.Check("Include website links", settings.ShareLink);
        panel.Children.Add(names);
        panel.Children.Add(links);
        var footer = new StackPanel { Margin = new Thickness(20, 0, 20, 12) };
        footer.Children.Add(ui.Divider());
        feedback = ui.Text("", 12, ui.Muted, wrap: true);
        Ui.Add(footer, feedback, 0, 8, 0, 7);
        var actions = Ui.Horizontal();
        Ui.Add(actions, ui.Button("Save and enable", Save, primary: true), 0, 0, 7);
        test = ui.Button("Send test", () => _ = Test());
        actions.Children.Add(test);
        footer.Children.Add(actions);
        pause = ui.Button("Pause phone alerts", () =>
        {
            app.SaveNotificationPreferences(app.NotificationPreferences with { PhoneAlerts = false });
            Report("Phone alerts paused.", false);
            RefreshActions();
        }, ghost: true);
        pause.HorizontalAlignment = HorizontalAlignment.Left;
        Ui.Add(footer, pause, 0, 6);
        provider.SelectionChanged += (_, _) => { token.Clear(); RefreshFields(); };
        RefreshFields();
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(Ui.Scroll(panel));
        Content = root;
    }

    private Channel Selected => provider.SelectedItem as string == "Telegram" ? Channel.Telegram : Channel.Ntfy;

    private void RefreshFields()
    {
        foreach (var control in new FrameworkElement[] { server, topic, token, chat })
            if (control.Parent is Panel parent) parent.Children.Remove(control);
        fields.Children.Clear();
        if (Selected == Channel.Ntfy)
        {
            Ui.Add(fields, ui.Text("Subscribe to an access-controlled topic in the ntfy phone app. Use a publishing token from the same server.",
                13, ui.Muted, wrap: true), 0, 0, 0, 11);
            fields.Children.Add(ui.Field("Server", server));
            fields.Children.Add(ui.Field("Private topic", topic));
            fields.Children.Add(ui.Field("Publishing token", token, CredentialHint("ntfy")));
        }
        else
        {
            Ui.Add(fields, ui.Text("Create a Telegram bot with BotFather, then open the bot chat and tap Start.",
                13, ui.Muted, wrap: true), 0, 0, 0, 11);
            fields.Children.Add(ui.Field("Bot token", token, CredentialHint("telegram")));
            fields.Children.Add(ui.Field("Numeric chat ID", chat, CredentialHint("telegram-chat")));
        }
        RefreshActions();
    }

    private void RefreshActions()
    {
        test.IsEnabled = app.PhoneConnected && app.NotificationPreferences.Enabled.HasFlag(Selected);
        pause.Visibility = app.PhoneConnected ? Visibility.Visible : Visibility.Collapsed;
    }

    private string? CredentialHint(string key) => Saved(key) ? "Leave blank to keep the saved credential." : null;

    private bool Saved(string key)
    {
        try { return !string.IsNullOrWhiteSpace(app.Secrets.Read(key)); }
        catch (SourceException) { return false; }
    }

    private void Save()
    {
        try
        {
            var value = app.NotificationPreferences;
            var formToken = token.Password.Trim();
            if (Selected == Channel.Ntfy)
            {
                var endpoint = SourceSafety.HttpUri(server.Text.Trim(), true);
                if (endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0 ||
                    !Conditions.Pattern(@"^[A-Za-z0-9_-]{1,64}\z").IsMatch(topic.Text.Trim()))
                    throw new ArgumentException("Enter the HTTPS server and a valid private topic.");
                if (formToken.Length == 0 && (!Saved("ntfy") || value.NtfyServer.TrimEnd('/') != endpoint.AbsoluteUri.TrimEnd('/')))
                    throw new ArgumentException("Enter a publishing token for this server.");
                if (formToken.Length != 0) app.Secrets.Write("ntfy", formToken);
                value = value with { NtfyServer = endpoint.AbsoluteUri, NtfyTopic = topic.Text.Trim() };
            }
            else
            {
                var chatId = chat.Password.Trim();
                if (formToken.Length == 0 ? !Saved("telegram") :
                    !Conditions.Pattern(@"^[0-9]+:[A-Za-z0-9_-]+\z").IsMatch(formToken))
                    throw new ArgumentException("Enter a valid Telegram bot token.");
                if (chatId.Length == 0 ? !Saved("telegram-chat") : !long.TryParse(chatId, out _))
                    throw new ArgumentException("Enter a numeric Telegram chat ID.");
                if (formToken.Length != 0) app.Secrets.Write("telegram", formToken);
                if (chatId.Length != 0) app.Secrets.Write("telegram-chat", chatId);
            }

            var channels = (value.Enabled & ~(Channel.Ntfy | Channel.Telegram)) | Selected;
            app.SaveNotificationPreferences(value with { Enabled = channels, PhoneAlerts = true,
                ShareNames = names.IsChecked == true, ShareLink = links.IsChecked == true, ShareValues = false });
            token.Clear();
            chat.Clear();
            Report("Phone alerts enabled for new watches. Send a test to check your connection.", false);
            RefreshActions();
        }
        catch (Exception error) { Report(error is ArgumentException or SourceException ? error.Message : "WATCH could not save the connection.", true); }
    }

    private async Task Test()
    {
        test.IsEnabled = false;
        try { Report(await app.TestNotification(Selected) + " Check your phone for the message.", false); }
        catch (Exception error) { Report(Scheduler.SafeFailure(error).Message, true); }
        finally { RefreshActions(); }
    }

    private void Report(string message, bool failure)
    {
        feedback.Text = message;
        feedback.Foreground = failure ? ui.Failure : ui.Muted;
    }
}
