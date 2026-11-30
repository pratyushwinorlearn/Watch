using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Watch.Desktop;

internal sealed class CompactWindow : GlassWindow
{
    private readonly WatchApp app;
    private StackPanel active = new();
    private StackPanel recent = new();
    private TextBlock activeTitle = new();
    private TextBlock phoneStatus = new();
    private Button connect = null!;
    private Window? child;
    private Action? refreshHistory;
    private string watchSnapshot = "";
    private string historySnapshot = "";
    private Ui Ui => app.Palette;
    public nint Handle => new WindowInteropHelper(this).Handle;

    public CompactWindow(WatchApp app) : base(app)
    {
        this.app = app;
        Title = "WATCH";
        Width = 500;
        Height = 580;
        MinWidth = 450;
        MinHeight = 430;
        MaxWidth = 550;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        UseLayoutRounding = true;
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Watch.ico"));
        Closing += (_, e) =>
        {
            if (app.IsExiting) return;
            e.Cancel = true;
            child?.Close();
            if (app.Preferences.MinimizeToTray) Hide();
            else _ = app.Quit();
        };
        Rebuild();
    }

    public void Rebuild()
    {
        watchSnapshot = "";
        historySnapshot = "";
        var root = new DockPanel { LastChildFill = true };
        var header = new Grid { Margin = new Thickness(22, 7, 21, 17) };
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var brand = Ui.Horizontal();
        var mark = new Border { Width = 37, Height = 37, CornerRadius = new(11), Background = Ui.Rail, BorderBrush = Ui.StrongLine,
            BorderThickness = new Thickness(1), Child = Ui.Icon("eye", 22, Ui.Ink) };
        brand.Children.Add(mark);
        Ui.Add(brand, Ui.Text("WATCH", 22, bold: true), 10);
        Ui.Cell(header, brand, 0);
        var headerActions = Ui.Horizontal();
        Ui.Add(headerActions, Ui.Button("Add Watch", () => app.AddWatch(), "plus", primary: true), 0, 0, 6);
        headerActions.Children.Add(Ui.Button("Settings", ShowSettings, "settings", ghost: true, onlyIcon: true));
        Ui.Cell(header, headerActions, 1);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new DockPanel { LastChildFill = true, Margin = new Thickness(20, 10, 20, 10) };
        connect = Ui.Button("Connect Phone", ShowPhone, ghost: true);
        DockPanel.SetDock(connect, Dock.Right);
        footer.Children.Add(connect);
        var device = Ui.Horizontal();
        device.Children.Add(Ui.Icon("phone", 16, Ui.Muted));
        phoneStatus = Ui.Text("", 12, Ui.Muted);
        Ui.Add(device, phoneStatus, 8);
        footer.Children.Add(device);
        var footerFrame = new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0), Background = Ui.Rail, Child = footer };
        DockPanel.SetDock(footerFrame, Dock.Bottom);
        root.Children.Add(footerFrame);

        var content = new StackPanel { Margin = new Thickness(20, 0, 20, 17) };
        content.Children.Add(Ui.Divider());
        activeTitle = Ui.Text("Active watches", 14, bold: true);
        Ui.Add(content, activeTitle, 0, 15, 0, 9);
        active = new StackPanel();
        content.Children.Add(active);
        Ui.Add(content, Ui.Divider(), 0, 14, 0, 10);
        var historyHeader = new DockPanel();
        var historyButton = Ui.Button("History", ShowHistory, "right", ghost: true);
        DockPanel.SetDock(historyButton, Dock.Right);
        historyHeader.Children.Add(historyButton);
        historyHeader.Children.Add(Ui.Text("Recent notifications", 14, bold: true));
        Ui.Add(content, historyHeader, 0, 0, 0, 7);
        recent = new StackPanel();
        content.Children.Add(recent);
        root.Children.Add(Ui.Scroll(content));
        Present(root, minimize: true);
        UpdateData();
    }

    public void UpdateFooter()
    {
        if (connect is null) return;
        var connected = app.PhoneConnected;
        phoneStatus.Text = connected ? "Phone alerts enabled" : "Phone disconnected";
        phoneStatus.Foreground = connected ? Ui.Success : Ui.Muted;
        connect.Content = connected ? "Phone settings" : "Connect Phone";
        System.Windows.Automation.AutomationProperties.SetName(connect, connect.Content.ToString());
    }

    public void UpdateData()
    {
        UpdateFooter();
        var entries = app.Entries.Where(entry => entry.Status.Enabled || entry.Status.State == WatchState.Paused)
            .OrderBy(entry => entry.Config.Created).ToArray();
        var signature = string.Join("|", entries.Select(entry => $"{entry.Config.Id}:{entry.Status.State}:{entry.Status.Error}:{entry.Config.Name}"));
        if (signature != watchSnapshot || active.Children.Count == 0)
        {
            watchSnapshot = signature;
            activeTitle.Text = entries.Length == 0 ? "Active watches" : $"Active watches · {entries.Count(entry => entry.Status.Enabled)}";
            active.Children.Clear();
            if (entries.Length == 0) Ui.Add(active, Ui.Text("Choose a browser tab or application to start watching.", 13, Ui.Muted, wrap: true), 0, 7, 0, 10);
            foreach (var entry in entries)
            {
                active.Children.Add(WatchRow(entry));
                active.Children.Add(Ui.Divider());
            }
        }

        var events = app.Store.Notifications(4);
        var history = string.Join("/", events.Select(record => $"{record.Event.Id}:{string.Join(",", record.Deliveries.Select(row => row.Id))}"));
        if (history != historySnapshot || recent.Children.Count == 0)
        {
            historySnapshot = history;
            recent.Children.Clear();
            if (events.Count == 0) Ui.Add(recent, Ui.Text("Notifications will appear here.", 13, Ui.Muted), 0, 6, 0, 5);
            foreach (var entry in events)
            {
                recent.Children.Add(NotificationRow(app, entry, false, null));
                recent.Children.Add(Ui.Divider());
            }
        }
        refreshHistory?.Invoke();
    }

    private FrameworkElement WatchRow(WatchEntry entry)
    {
        var config = entry.Config;
        var pane = new DockPanel { LastChildFill = true, MinHeight = 56 };
        var row = Ui.Horizontal();
        var pending = entry.Status.State == WatchState.Paused;
        if (app.CanOpen(entry))
            row.Children.Add(Ui.Button("Open " + config.Name, () => app.Open(entry), "upRight", ghost: true, onlyIcon: true));
        row.Children.Add(Ui.Button((pending ? "Resume " : "Pause ") + config.Name,
            () => app.Pause(config.Id, !pending), pending ? "play" : "pause", ghost: true, onlyIcon: true));
        row.Children.Add(Ui.Button("Stop " + config.Name, () => app.StopWatch(config.Id), "stop", ghost: true, onlyIcon: true));
        row.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(row, Dock.Right);
        pane.Children.Add(row);

        var browser = BrowserTabTarget.From(config.Source);
        var target = QuickSources.Read(config.Source)?.Window;
        var icon = IconFor(Ui, target ?? AppForBrowser(browser?.Browser), browser is not null);
        DockPanel.SetDock(icon, Dock.Left);
        Ui.Add(pane, icon, 1, 0, 10);
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        name.Children.Add(Ui.Text(config.Name, 13, Ui.Ink, true));
        var caption = Ui.Text(WatchLabel(entry), 11, entry.Status.State is WatchState.Error or WatchState.Authentication ? Ui.Failure : Ui.Muted);
        caption.ToolTip = entry.Status.Error;
        Ui.Add(name, caption, 0, 4);
        pane.Children.Add(name);
        return pane;
    }

    internal static string WatchLabel(WatchEntry entry) => entry.Status.State switch
    {
        WatchState.Paused => "Paused",
        WatchState.Authentication => "Access needed",
        WatchState.Error => entry.Status.Error ?? "Check failed",
        WatchState.Unavailable when entry.Status.Error?.StartsWith("Allow this site") == true => "Site access needed · open browser extension",
        WatchState.Unavailable when entry.Status.Error?.StartsWith("The selection is covered") == true => "Covered · bring into view",
        WatchState.Unavailable => entry.Status.Error ?? "Temporarily unavailable",
        _ when entry.Status.Checked is null => "Getting baseline",
        _ => "Watching"
    };

    internal static FrameworkElement IconFor(Ui ui, WindowTarget? target, bool browser)
    {
        if (target is not null && DesktopTargets.Icon(target) is { } image)
            return new Image { Width = 21, Height = 21, Source = image, VerticalAlignment = VerticalAlignment.Center };
        return ui.Icon(browser ? "globe" : "display", 20, ui.Muted);
    }

    internal static WindowTarget? AppForBrowser(string? browser)
    {
        if (browser is null) return null;
        var name = browser == "Edge" ? "msedge" : "chrome";
        return DesktopTargets.Windows().Select(DesktopTargets.Describe).FirstOrDefault(target =>
            target?.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase) == true);
    }

    private void ShowPhone() => ShowChild(new PhoneWindow(app));

    public void ShowSettings() => ShowChild(new SettingsWindow(app));
    public void ShowBrowser() => ShowChild(new BrowserSetupWindow(app));

    public void ShowHistory()
    {
        var history = new GlassWindow(app) { Title = "WATCH History", Width = 540, Height = 600,
            MinWidth = 460, MinHeight = 435, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel { Margin = new Thickness(20) };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var list = new StackPanel();
        var previous = "";
        void Draw()
        {
            var snapshots = app.Store.Notifications(150);
            var signature = string.Join("/", snapshots.Select(record =>
                $"{record.Event.Id}:{record.Pending}:{string.Join(",", record.Deliveries.Select(row => row.Id))}"));
            if (signature == previous && list.Children.Count != 0) return;
            previous = signature;
            list.Children.Clear();
            if (snapshots.Count == 0) Ui.Add(list, Ui.Text("No notifications yet.", 13, Ui.Muted), 0, 10);
            foreach (var record in snapshots)
            {
                list.Children.Add(NotificationRow(app, record, true, () => { app.Store.ClearNotification(record.Event); Draw(); app.Refresh(); }));
                list.Children.Add(Ui.Divider());
            }
        }
        var clear = Ui.Button("Clear history", () =>
        {
            if (MessageBox.Show(history, "Clear all notification history?", "WATCH", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            app.Store.ClearNotificationHistory();
            Draw();
            app.Refresh();
        }, ghost: true);
        DockPanel.SetDock(clear, Dock.Right);
        top.Children.Add(clear);
        top.Children.Add(Ui.Text("Notification history", 23, bold: true));
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(Ui.Scroll(list));
        history.Present(root);
        Draw();
        if (child is not null) { child.Activate(); return; }
        refreshHistory = Draw;
        history.Closed += (_, _) => refreshHistory = null;
        ShowChild(history);
    }

    private void ShowChild(Window next)
    {
        if (child is not null) { child.Activate(); return; }
        child = next;
        if (!app.IsolatedProfile && IsVisible) child.Owner = this;
        else { child.ShowInTaskbar = true; child.WindowStartupLocation = WindowStartupLocation.CenterScreen; }
        child.Closed += (_, _) => { child = null; UpdateData(); };
        child.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { next.Close(); e.Handled = true; } };
        child.Show();
        child.Activate();
    }

    internal static FrameworkElement NotificationRow(WatchApp app, NotificationRecord item, bool details, Action? clear)
    {
        var ui = app.Palette;
        var evt = item.Event;
        var row = new DockPanel { MinHeight = details ? 60 : 54, Margin = new Thickness(0, 4, 0, 5) };
        var actions = Ui.Horizontal();
        var entry = app.Entries.FirstOrDefault(watch => watch.Config.Id == evt.WatchId);
        if (evt.Link is not null || (entry is not null && app.CanOpen(entry)))
            actions.Children.Add(ui.Button("Open notification source", () => app.Open(evt), "upRight", ghost: true, onlyIcon: true));
        if (clear is not null) actions.Children.Add(ui.Button("Clear this notification", clear, "close", ghost: true, onlyIcon: true));
        actions.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        var icon = ui.Icon(evt.Tone == EventTone.Error ? "warning" : evt.Tone == EventTone.Success ? "check" : "bell",
            17, evt.Tone == EventTone.Error ? ui.Failure : evt.Tone == EventTone.Success ? ui.Success : ui.Muted);
        DockPanel.SetDock(icon, Dock.Left);
        Ui.Add(row, icon, 2, 0, 10);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(ui.Text(evt.Title is { Length: > 0 } title ? $"{title} · {evt.Name}" : evt.Name, 13, ui.Ink, true));
        Ui.Add(text, ui.Text(evt.Summary, 12, ui.Muted, wrap: true), 0, 2);
        Ui.Add(text, ui.Text(evt.Time.ToLocalTime().ToString("G"), 11, ui.Muted), 0, 3);
        foreach (var delivery in item.Deliveries)
        {
            var brief = delivery.Kind == "Delivered" ? delivery.Channel is Channel.Ntfy or Channel.Telegram ? "Published" : "Submitted"
                : item.Pending.HasFlag(delivery.Channel) ? "Retrying" : "Failed";
            if (!details && delivery.Channel is not (Channel.Ntfy or Channel.Telegram)) continue;
            var line = ui.Text($"{delivery.Channel} · {brief}" + (details ? $" · {delivery.Summary}" : ""),
                11, delivery.Kind == "Delivered" ? ui.Muted : ui.Failure, wrap: details);
            Ui.Add(text, line, 0, 4);
        }
        if (details)
            foreach (var channel in Enum.GetValues<Channel>().Where(channel => channel != Channel.None &&
                evt.Destinations.HasFlag(channel) && item.Deliveries.All(row => row.Channel != channel)))
                Ui.Add(text, ui.Text($"{channel} · {(item.Pending.HasFlag(channel) ? "Queued" : "Cancelled")}", 11, ui.Muted), 0, 3);
        row.Children.Add(text);
        return row;
    }
}
