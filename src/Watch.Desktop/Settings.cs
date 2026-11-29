using System.Globalization;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal sealed partial class Dashboard
{
    private void SettingsPage(Panel page)
    {
        var preferences = app.Preferences;
        Heading(page, "Settings", "Manage appearance, tray behavior and local data.");
        var form = Form(page, "Appearance and island");
        var theme = Ui.Combo("Theme", new[] { "System", "Light", "Dark" }, preferences.Theme);
        var show = Ui.Check("Show the floating island", preferences.ShowIsland);
        var top = Ui.Check("Keep the island above other windows", preferences.Topmost);
        var hover = Ui.Check("Expand on hover", preferences.HoverExpand);
        var fullscreen = Ui.Check("Hide the island over fullscreen apps", preferences.HideFullscreen);
        var glass = Ui.Check("Use Windows Desktop Acrylic when available", preferences.Glass);
        var displays = new[] { new DisplayChoice("", "Primary display") }.Concat(Forms.Screen.AllScreens.Select((screen, index) =>
            new DisplayChoice(screen.DeviceName, $"Display {index + 1} · {screen.Bounds.Width} × {screen.Bounds.Height}"))).ToArray();
        var display = Ui.Combo("Monitor", displays, displays.FirstOrDefault(screen => screen.Id == preferences.Monitor));
        var scale = Ui.Input("Island scale", Math.Round(preferences.Scale * 100).ToString(CultureInfo.InvariantCulture));
        var tint = Ui.Input("Island tint", Math.Round(preferences.Tint * 100).ToString(CultureInfo.InvariantCulture));
        Pair(form, "Theme", theme, "Monitor", display);
        Pair(form, "Scale percent (80–150)", scale, "Glass tint percent (15–75)", tint);
        foreach (var check in new[] { show, top, hover, fullscreen, glass }) form.Children.Add(check);
        Ui.Add(form, Ui.Button("Reset island position", () =>
        {
            app.SavePreferences(app.Preferences with { IslandX = null, IslandY = null, Monitor = "" });
            display.SelectedIndex = 0;
        }), 0, 8);

        var phone = Form(page, "Phone notifications");
        var phonePrefs = app.NotificationPreferences;
        var send = Ui.Check("Send WATCH alerts to my phone", phonePrefs.PhoneAlerts &&
            (phonePrefs.Enabled & (Channel.Ntfy | Channel.Telegram)) != Channel.None);
        phone.Children.Add(send);
        send.IsEnabled = (phonePrefs.Enabled & (Channel.Ntfy | Channel.Telegram)) != Channel.None;
        send.Click += (_, _) => app.SaveNotificationPreferences(app.NotificationPreferences with { PhoneAlerts = send.IsChecked == true });
        Ui.Add(phone, Ui.Button("Connect phone", () => Navigate("Integrations"), "upRight"), 0, 7);

        var behavior = Form(page, "Startup and shortcuts");
        var tray = Ui.Check("Keep watching in the tray when the dashboard closes", preferences.MinimizeToTray);
        var startup = Ui.Check("Start WATCH when I sign in to Windows", !app.IsolatedProfile && Native.StartupEnabled());
        startup.IsEnabled = !app.IsolatedProfile;
        behavior.Children.Add(tray);
        behavior.Children.Add(startup);
        var hotkey = Ui.Input("Open WATCH shortcut", preferences.OpenShortcut);
        var visualKey = Ui.Input("Visual watch shortcut", preferences.VisualShortcut);
        Pair(behavior, "Open dashboard shortcut", hotkey, "Select something to watch shortcut", visualKey);
        if (app.ShortcutStatus is not null) Ui.Add(behavior, Ui.Text(app.ShortcutStatus, 12, Ui.Failure, wrap: true), 0, 0, 0, 7);

        var data = Form(page, "Monitoring and data");
        var interval = Ui.Input("Default interval", preferences.DefaultInterval.ToString(CultureInfo.InvariantCulture));
        var retention = Ui.Input("History retention", preferences.RetentionDays.ToString(CultureInfo.InvariantCulture));
        Pair(data, "Default interval in seconds", interval, "History retention in days (1–365)", retention);
        var feedback = Ui.Text("", 12, Ui.Muted, wrap: true);
        Ui.Add(data, feedback, 0, 0, 0, 8);
        var dataActions = new WrapPanel();
        Ui.Add(dataActions, Ui.Button("Export configurations", ExportWatches, "upRight"), 0, 0, 7, 6);
        Ui.Add(dataActions, Ui.Button("Import configurations", ImportWatches), 0, 0, 7, 6);
        dataActions.Children.Add(Ui.Button("Open data folder", () => app.OpenSource(app.DataDirectory, SourceKind.Folder), "folder"));
        data.Children.Add(dataActions);
        var privacy = Form(page, "Privacy and about");
        var version = typeof(WatchApp).Assembly.GetName().Version?.ToString(3) ?? "";
        privacy.Children.Add(Ui.Text("WATCH " + version + "  ·  Stop Checking. Start Watching.", 14, Ui.Ink, true, true));
        Ui.Add(privacy, Ui.Text("Watches and history stay on this device. Monitoring contacts the endpoints you configure. " +
            "Mobile messages and AI requests require separate setup. Screen watches sample an explicitly selected region and process it locally. " +
            "Pause All stops future checks, including screen capture.", 13, Ui.Muted, wrap: true), 0, 7, 0, 4);
        var save = Ui.Button("Save settings", () => WithStatus(feedback, () =>
        {
            var monitor = (display.SelectedItem as DisplayChoice)?.Id ?? "";
            var current = app.Preferences;
            var updated = current with
            {
                Theme = theme.SelectedItem?.ToString() ?? "System",
                ShowIsland = show.IsChecked == true, Topmost = top.IsChecked == true, HoverExpand = hover.IsChecked == true,
                HideFullscreen = fullscreen.IsChecked == true, Glass = glass.IsChecked == true,
                Scale = Number(scale, 80, 150) / 100d, Tint = Number(tint, 15, 75) / 100d,
                Monitor = monitor, IslandX = monitor == current.Monitor ? current.IslandX : null,
                IslandY = monitor == current.Monitor ? current.IslandY : null,
                MinimizeToTray = tray.IsChecked == true, RetentionDays = Number(retention, 1, 365),
                DefaultInterval = Number(interval, 2, 86400), OpenShortcut = hotkey.Text.Trim(), VisualShortcut = visualKey.Text.Trim()
            };
            if (!app.IsolatedProfile && (startup.IsChecked == true) != Native.StartupEnabled())
                Native.SetStartup(startup.IsChecked == true);
            app.SavePreferences(updated);
            return app.ShortcutStatus ?? "Settings saved.";
        }), primary: true);
        Ui.Add(page, save, 0, 5);
        save.HorizontalAlignment = HorizontalAlignment.Left;
    }

    private sealed record DisplayChoice(string Id, string Label) { public override string ToString() => Label; }

    private void Notifications(Panel page)
    {
        var existing = app.NotificationPreferences;
        Heading(page, "Notifications", "Choose how WATCH tells you when a condition is satisfied.");
        var local = Form(page, "Delivery destinations");
        var channels = Enum.GetValues<Channel>().Where(channel => channel != Channel.None).ToDictionary(channel => channel,
            channel => Ui.Check(channel == Channel.Ntfy ? "ntfy" : channel.ToString(), existing.Enabled.HasFlag(channel)));
        var options = new WrapPanel();
        foreach (var check in channels.Values) options.Children.Add(check);
        local.Children.Add(options);
        Ui.Add(local, Ui.Text("New selections use these destinations automatically. Set up phone delivery once under Settings → Connect phone.", 12, Ui.Muted, wrap: true), 0, 3);
        var quiet = Form(page, "Quiet hours");
        var dnd = Ui.Check("Do not disturb", existing.DoNotDisturb);
        var enable = Ui.Check("Enable quiet hours", existing.QuietHours);
        quiet.Children.Add(dnd);
        quiet.Children.Add(enable);
        var start = Ui.Input("Quiet start hour", existing.QuietStart.ToString(CultureInfo.InvariantCulture));
        var end = Ui.Input("Quiet end hour", existing.QuietEnd.ToString(CultureInfo.InvariantCulture));
        Pair(quiet, "Start hour (0–23)", start, "End hour (0–23)", end);
        var seconds = Ui.Input("Island notification duration", existing.IslandSeconds.ToString(CultureInfo.InvariantCulture));
        quiet.Children.Add(Ui.Field("Island notification seconds (3–30)", seconds));
        var privacy = Form(page, "Mobile message content");
        var name = Ui.Check("Include watch names", existing.ShareNames);
        var values = Ui.Check("Include detected values", existing.ShareValues);
        var link = Ui.Check("Include HTTPS source links without query strings", existing.ShareLink);
        privacy.Children.Add(name);
        privacy.Children.Add(values);
        privacy.Children.Add(link);
        var status = Ui.Text("", 12, Ui.Muted, wrap: true);
        Ui.Add(page, status, 0, 0, 0, 10);
        var actions = new WrapPanel();
        Ui.Add(actions, Ui.Button("Save preferences", () => WithStatus(status, () =>
        {
            var begin = Number(start, 0, 23);
            var finish = Number(end, 0, 23);
            if (enable.IsChecked == true && begin == finish) throw new ArgumentException("Choose different start and end hours.");
            var enabled = channels.Where(pair => pair.Value.IsChecked == true).Aggregate(Channel.None, (mask, pair) => mask | pair.Key);
            app.SaveNotificationPreferences(app.NotificationPreferences with
            {
                Enabled = enabled, DoNotDisturb = dnd.IsChecked == true, QuietHours = enable.IsChecked == true,
                QuietStart = begin, QuietEnd = finish, ShareNames = name.IsChecked == true,
                ShareValues = values.IsChecked == true, ShareLink = link.IsChecked == true, IslandSeconds = Number(seconds, 3, 30)
            });
            return "Notification preferences saved.";
        }), primary: true), 0, 0, 8);
        foreach (var channel in new[] { Channel.Island, Channel.Windows, Channel.Sound })
            Ui.Add(actions, TestButton($"Test {channel.ToString().ToLowerInvariant()}", channel, status), 0, 0, 7);
        page.Children.Add(actions);
    }

    private void Integrations(Panel page)
    {
        Heading(page, "Connect phone", "Set up ntfy or Telegram once to receive alerts from new watches.");
        var settings = app.NotificationPreferences;

        var ntfy = Form(page, "ntfy mobile push");
        Ui.Add(ntfy, Ui.Text("Install ntfy on your phone. Subscribe to an access-controlled server and topic using your subscriber credentials. " +
            "Use a separate publishing access token in WATCH.", 13, Ui.Muted, wrap: true), 0, 0, 0, 13);
        var server = Ui.Input("ntfy server", settings.NtfyServer);
        var topic = Ui.Input("ntfy topic", settings.NtfyTopic);
        Pair(ntfy, "Server URL", server, "Private topic", topic);
        var ntfyToken = Ui.Password("ntfy publishing access token");
        ntfy.Children.Add(Ui.Field("Publishing access token", ntfyToken, CredentialHint("ntfy")));
        var ntfyEnabled = Ui.Check("Enable ntfy delivery", settings.Enabled.HasFlag(Channel.Ntfy));
        ntfy.Children.Add(ntfyEnabled);
        IntegrationActions(ntfy, "ntfy", Channel.Ntfy, () =>
        {
            var uri = SourceSafety.HttpUri(server.Text.Trim(), true);
            var topicName = topic.Text.Trim();
            if (uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
                (ntfyEnabled.IsChecked == true && !Conditions.Pattern(@"^[A-Za-z0-9_-]{1,64}\z").IsMatch(topicName)))
                throw new ArgumentException("Enter a server URL and a valid private topic.");
            if (ntfyToken.Password.Length > 0) { app.Secrets.Write("ntfy", ntfyToken.Password); ntfyToken.Clear(); }
            if (ntfyEnabled.IsChecked == true && !HasCredential("ntfy")) throw new ArgumentException("Enter an ntfy access token.");
            var value = app.NotificationPreferences;
            app.SaveNotificationPreferences(value with { NtfyServer = uri.AbsoluteUri, NtfyTopic = topicName,
                Enabled = Toggle(value.Enabled, Channel.Ntfy, ntfyEnabled.IsChecked == true) });
            return "ntfy saved. Test publishing, then check your phone.";
        });

        var telegram = Form(page, "Telegram bot");
        Ui.Add(telegram, Ui.Text("Create a bot with BotFather, open a conversation with it and tap Start. Enter the bot token and the numeric chat ID. " +
            "Use a test notification to verify that the bot can send to the chat.", 13, Ui.Muted, wrap: true), 0, 0, 0, 13);
        var bot = Ui.Password("Telegram bot token");
        var chat = Ui.Password("Telegram numeric chat ID");
        Pair(telegram, "Bot token", bot, "Chat ID", chat);
        Ui.Add(telegram, Ui.Text(CredentialHint("telegram") + " " + (HasCredential("telegram-chat") ? "A chat ID is saved." : ""), 12, Ui.Muted), 0, 0, 0, 4);
        var telegramEnabled = Ui.Check("Enable Telegram delivery", settings.Enabled.HasFlag(Channel.Telegram));
        telegram.Children.Add(telegramEnabled);
        IntegrationActions(telegram, "telegram", Channel.Telegram, () =>
        {
            if (bot.Password.Length > 0 && !Conditions.Pattern(@"^[0-9]+:[A-Za-z0-9_-]+\z").IsMatch(bot.Password))
                throw new ArgumentException("Enter a valid Telegram bot token.");
            if (chat.Password.Length > 0 && !long.TryParse(chat.Password, out _)) throw new ArgumentException("Enter a numeric chat ID.");
            if (bot.Password.Length > 0) { app.Secrets.Write("telegram", bot.Password); bot.Clear(); }
            if (chat.Password.Length > 0) { app.Secrets.Write("telegram-chat", chat.Password); chat.Clear(); }
            if (telegramEnabled.IsChecked == true && (!HasCredential("telegram") || !HasCredential("telegram-chat")))
                throw new ArgumentException("Add the bot token and chat ID.");
            var value = app.NotificationPreferences;
            app.SaveNotificationPreferences(value with { Enabled = Toggle(value.Enabled, Channel.Telegram, telegramEnabled.IsChecked == true) });
            return "Telegram saved. Test delivery, then check your chat.";
        });

        var github = Form(page, "GitHub");
        var githubKey = Ui.Password("GitHub token");
        github.Children.Add(Ui.Field("Optional GitHub token", githubKey, "Use a fine-grained read token for private repositories. " + CredentialHint("github")));
        IntegrationActions(github, "github", Channel.None, () =>
        {
            if (githubKey.Password.Length == 0) throw new ArgumentException("Enter a token to save.");
            app.Secrets.Write("github", githubKey.Password);
            githubKey.Clear();
            return "GitHub token saved for this Windows user.";
        });

        var provider = app.Store.Settings("ai", new AiSettings());
        var ai = Form(page, "AI watch drafts");
        Ui.Add(ai, Ui.Text("Use Ollama or an OpenAI-compatible chat-completions endpoint that supports JSON mode. " +
            "The provider receives the instructions you submit from the watch editor.", 13, Ui.Muted, wrap: true), 0, 0, 0, 13);
        var endpoint = Ui.Input("AI endpoint", provider.Endpoint);
        var model = Ui.Input("AI model", provider.Model);
        Pair(ai, "Chat completions endpoint", endpoint, "Model ID", model);
        var aiKey = Ui.Password("AI provider token");
        ai.Children.Add(Ui.Field("Optional API token", aiKey, CredentialHint("ai")));
        var aiEnabled = Ui.Check("Enable requests to this provider from the watch editor", provider.Enabled);
        ai.Children.Add(aiEnabled);
        IntegrationActions(ai, "ai", Channel.None, () =>
        {
            var uri = SourceSafety.HttpUri(endpoint.Text.Trim(), true);
            if (uri.Query.Length > 0 || uri.Fragment.Length > 0) throw new ArgumentException("Remove the query and fragment from the endpoint.");
            if (aiEnabled.IsChecked == true && string.IsNullOrWhiteSpace(model.Text)) throw new ArgumentException("Enter a model ID.");
            if (aiKey.Password.Length > 0) { app.Secrets.Write("ai", aiKey.Password); aiKey.Clear(); }
            app.Store.Settings("ai", new AiSettings(aiEnabled.IsChecked == true, uri.AbsoluteUri, model.Text.Trim()), save: true);
            return "AI provider settings saved.";
        });
    }

    private void IntegrationActions(Panel panel, string key, Channel channel, Func<string> save)
    {
        var status = Ui.Text("", 12, Ui.Muted, wrap: true);
        Ui.Add(panel, status, 0, 3, 0, 8);
        var actions = new WrapPanel();
        Ui.Add(actions, Ui.Button("Save", () => WithStatus(status, save), primary: true), 0, 0, 8, 4);
        if (channel != Channel.None)
            Ui.Add(actions, TestButton("Send test notification", channel, status, confirm: true), 0, 0, 8, 4);
        actions.Children.Add(Ui.Button("Remove saved credential", () =>
        {
            if (MessageBox.Show("Remove the saved credential for this integration?", "Remove credential",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            WithStatus(status, () =>
            {
                app.Secrets.Delete(key);
                if (key == "telegram") app.Secrets.Delete("telegram-chat");
                if (channel != Channel.None)
                    app.SaveNotificationPreferences(app.NotificationPreferences with { Enabled = app.NotificationPreferences.Enabled & ~channel });
                return "Saved credential removed.";
            });
        }, ghost: true));
        panel.Children.Add(actions);
    }

    private Button TestButton(string label, Channel channel, TextBlock status, bool confirm = false)
    {
        var button = Ui.Button(label, () => { });
        button.Click += async (_, _) =>
        {
            if (confirm && MessageBox.Show("Send a test to the saved destination?", "WATCH test",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            button.IsEnabled = false;
            status.Text = "Sending test…";
            try
            {
                status.Text = await app.TestNotification(channel);
                status.Foreground = Ui.Success;
            }
            catch (Exception error) { status.Text = Scheduler.SafeFailure(error).Message; status.Foreground = Ui.Failure; }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private StackPanel Form(Panel page, string title)
    {
        var body = new StackPanel();
        Ui.Add(body, Ui.Text(title, 17, bold: true), 0, 0, 0, 13);
        Ui.Add(page, Ui.Surface(body, 16), 0, 0, 0, 14);
        return body;
    }

    private void Pair(Panel panel, string first, FrameworkElement a, string second, FrameworkElement b)
    {
        var columns = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        Ui.Add(columns, Ui.Field(first, a), 0, 0, 7, 13);
        Ui.Add(columns, Ui.Field(second, b), 7, 0, 0, 13);
        panel.Children.Add(columns);
    }

    private static int Number(TextBox input, int min, int max)
    {
        if (!int.TryParse(input.Text, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            throw new ArgumentException($"Enter a number from {min} to {max}.");
        return value;
    }

    private void WithStatus(TextBlock status, Func<string> action)
    {
        try { status.Text = action(); status.Foreground = Ui.Muted; }
        catch (Exception error)
        {
            status.Text = error is ArgumentException or SourceException ? error.Message : "WATCH could not save the settings.";
            status.Foreground = Ui.Failure;
        }
    }

    private bool HasCredential(string key)
    {
        try { return !string.IsNullOrEmpty(app.Secrets.Read(key)); }
        catch (SourceException) { return false; }
    }

    private string CredentialHint(string key) => HasCredential(key)
        ? "A credential is saved. Enter a value to replace it." : "The credential is stored for this Windows user.";

    private static Channel Toggle(Channel channels, Channel channel, bool enabled) =>
        enabled ? channels | channel : channels & ~channel;

    private void ExportWatches() => ActionWithFeedback(() =>
    {
        var save = new SaveFileDialog { FileName = "watch-configurations.json", Filter = "WATCH JSON|*.json" };
        if (save.ShowDialog(this) != true) return;
        var exported = app.Entries.Select(e => e.Config).Select(config =>
        {
            var source = config.Source;
            if (source.Kind is SourceKind.Website or SourceKind.Api)
                source = source with { Target = SourceSafety.PublicHttpLink(SourceSafety.HttpUri(source.Target)) };
            return config with { Source = source };
        }).ToArray();
        File.WriteAllText(save.FileName, WatchStore.Encode(exported));
    });

    private void ImportWatches() => ActionWithFeedback(() =>
    {
        var open = new OpenFileDialog { Filter = "WATCH JSON|*.json", CheckFileExists = true };
        if (open.ShowDialog(this) != true) return;
        if (new FileInfo(open.FileName).Length > 2 * 1024 * 1024) throw new ArgumentException("Import files must be under 2 MB.");
        var items = WatchStore.Decode<WatchConfig[]>(File.ReadAllText(open.FileName));
        var count = app.Store.Import(items);
        app.Refresh(true);
        MessageBox.Show($"Imported {count} paused watches.", "WATCH");
    });
}

