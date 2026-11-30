using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using Drawing = System.Drawing;

namespace Watch.Desktop;

internal sealed record SourceChoice(string Title, string Subtitle, DesktopWindow? Window = null,
    BrowserTabOffer? Tab = null, WindowTarget? App = null);

internal sealed partial class WatchApp
{
    private SourcePicker? sources;
    public bool PhoneConnected => NotificationPreferences.PhoneAlerts &&
        (NotificationPreferences.Enabled & (Channel.Ntfy | Channel.Telegram)) != Channel.None;
    public string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "browser-extension");

    public void AddWatch(bool current = false)
    {
        if (exiting || locked || picker is not null || quickToolbar is not null) return;
        if (sources is not null) { sources.Activate(); return; }
        var focused = current ? DesktopTargets.Foreground() : nint.Zero;
        sources = new SourcePicker(this, focused);
        if (mainWindow?.IsVisible == true && !isolated) sources.Owner = mainWindow;
        var popup = sources;
        popup.Closed += (_, _) => sources = null;
        popup.Show();
        popup.Activate();
    }

    public void ConnectBrowser()
    {
        if (isolated) return;
        if (!File.Exists(Path.Combine(ExtensionFolder, "manifest.json")))
            throw new SourceException("Extract the complete WATCH ZIP to get the browser extension.", unavailable: false);
        NativeBrowserHost.Register(DataDirectory);
    }

    private WatchConfig NewWatch(string name, Source source, QuickRequest request)
    {
        return new WatchConfig(Guid.NewGuid(), SourceSafety.Clip(name.Trim(), 100), source, request.Rule,
            IntervalSeconds: source.Kind == SourceKind.Folder ? 6 : source.Kind == SourceKind.BrowserTab ? 4 : request.Cadence,
            Channels: NotificationPreferences.WatchChannels(),
            CooldownSeconds: request.Intent == QuickIntent.Meaningful ? 18 : 0, Created: DateTimeOffset.UtcNow).Validate();
    }

    public async Task StartSources(IEnumerable<SourceChoice> selected, CancellationToken token)
    {
        var choices = selected.ToArray();
        if (choices.Length is 0 or > 50) throw new ArgumentException("Select up to 50 sources.");
        var request = new QuickRequest(QuickIntent.Meaningful);
        var planned = new List<WatchConfig>();
        foreach (var choice in choices)
        {
            token.ThrowIfCancellationRequested();
            Source source;
            if (choice.Tab is { } tab)
                source = tab.Target.ToSource();
            else if (choice.Window is { } window)
            {
                var size = Drawing.Rectangle.Intersect(window.Bounds, System.Windows.Forms.SystemInformation.VirtualScreen);
                var dpi = Math.Max(96u, DesktopTargets.GetDpiForWindow(window.Handle));
                var header = Math.Min(size.Height / 4, (int)(58 * dpi / 96));
                if (size.Height > 80) { size.Y += header; size.Height -= header; }
                if (size.Width < 8 || size.Height < 8) throw new SourceException("Bring the selected window onto the screen.");
                var selection = new PickedArea(size, window, true, DesktopTargets.Displays(size), null);
                source = await quickSources.SourceFor(selection, request, token);
            }
            else continue;
            if (Entries.Any(entry => SameTarget(entry.Config.Source, source) &&
                (entry.Status.Enabled || entry.Status.State == WatchState.Paused)))
                continue;
            planned.Add(NewWatch(choice.Title, source, request));
        }
        if (planned.Count == 0) throw new SourceException("These sources already have watches.", unavailable: false);
        token.ThrowIfCancellationRequested();
        Store.SaveNew(planned);
        if (choices.Any(choice => choice.Window is not null))
        {
            mainWindow?.Hide();
            if (choices.Length == 1 && choices[0].App is { } source) _ = DesktopTargets.Open(source);
        }
        Refresh(true);
        island?.Started(planned.Count == 1 ? planned[0].Name : planned.Count + " sources");
    }

    internal bool AlreadyWatching(SourceChoice choice) => Entries.Any(entry =>
        (entry.Status.Enabled || entry.Status.State == WatchState.Paused) && (choice.Tab is { } tab
            ? SameTarget(entry.Config.Source, tab.Target.ToSource())
            : choice.App is { } window && QuickSources.Read(entry.Config.Source)?.Window is { } previous &&
                previous.Handle == window.Handle && previous.ProcessId == window.ProcessId));

    private static bool SameTarget(Source first, Source second)
    {
        if (BrowserTabTarget.From(first) is { } one && BrowserTabTarget.From(second) is { } two)
            return one.Session == two.Session && one.Id == two.Id && one.Origin == two.Origin;
        if (QuickSources.Read(first)?.Window is { } old && QuickSources.Read(second)?.Window is { } updated)
            return old.Handle == updated.Handle && old.ProcessId == updated.ProcessId && first.Target == second.Target;
        return first == second;
    }

    private async Task OpenTab(BrowserTabTarget tab)
    {
        if (await Browser.Open(tab, CancellationToken.None)) return;
        OpenSource(tab.Url, SourceKind.Website);
    }

    public void Open(HistoryItem item)
    {
        if (Store.Get(item.WatchId) is { } tracked) Open(tracked);
        else if (item.Link is { } link) OpenSource(link, item.Source == SourceKind.BrowserTab ? SourceKind.Website : item.Source);
    }
}

internal sealed class SourcePicker : WatchWindow
{
    private readonly WatchApp app;
    private readonly Ui ui;
    private readonly nint foreground;
    private readonly StackPanel list = new();
    private readonly TextBlock notice;
    private readonly Button start;
    private readonly Dictionary<SourceChoice, CheckBox> choices = new();
    private readonly CancellationTokenSource stop = new();
    private bool loading;
    private bool closed;

    public SourcePicker(WatchApp app, nint foreground) : base(app)
    {
        this.app = app;
        ui = app.Palette;
        this.foreground = foreground;
        Title = "Add Watch";
        Width = 490;
        Height = 575;
        MinWidth = 425;
        MinHeight = 415;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        ShowInTaskbar = app.IsolatedProfile;
        var root = new DockPanel { Margin = new Thickness(20), LastChildFill = true };
        var title = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var refresh = ui.Button("Refresh sources", () => _ = Load(), "refresh", ghost: true, onlyIcon: true);
        DockPanel.SetDock(refresh, Dock.Right);
        title.Children.Add(refresh);
        title.Children.Add(ui.Text("Add Watch", 24, bold: true));
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);

        var foot = new StackPanel { Margin = new Thickness(0, 13, 0, 0) };
        foot.Children.Add(ui.Divider());
        notice = ui.Text("", 12, ui.Muted, wrap: true);
        Ui.Add(foot, notice, 0, 8, 0, 5);
        var actions = new DockPanel { LastChildFill = true };
        start = ui.Button("Start Watching", () => _ = Submit(), primary: true);
        start.IsEnabled = false;
        DockPanel.SetDock(start, Dock.Right);
        actions.Children.Add(start);
        var region = ui.Button("Select screen region", () => { Close(); _ = app.SelectQuick(); }, "display", ghost: true);
        region.HorizontalAlignment = HorizontalAlignment.Left;
        actions.Children.Add(region);
        foot.Children.Add(actions);
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);
        root.Children.Add(Ui.Scroll(list));
        Content = root;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter && start.IsEnabled && Keyboard.FocusedElement is not Button)
            { _ = Submit(); e.Handled = true; }
        };
        Loaded += (_, _) => _ = Load();
        Closed += (_, _) => { closed = true; stop.Cancel(); };
    }

    private async Task Load()
    {
        if (loading || closed) return;
        loading = true;
        var preselected = choices.Where(pair => pair.Value.IsChecked == true).Select(pair => Identity(pair.Key)).ToHashSet();
        try
        {
            var windows = DesktopTargets.Windows().Where(DesktopTargets.IsPickable)
                .Select(window => (Window: window, App: DesktopTargets.Describe(window)))
                .Where(item => item.App is not null && !item.App.ProcessName.Equals("Watch", StringComparison.OrdinalIgnoreCase))
                .Take(140).ToArray();
            var tabs = await app.Browser.Tabs(stop.Token);
            if (closed) return;
            var active = windows.FirstOrDefault(item => item.Window.Handle == foreground).App;
            var browserName = active?.ProcessName.ToLowerInvariant() switch { "chrome" => "Chrome", "msedge" => "Edge", _ => "" };
            var currentTab = browserName == "" ? null : tabs.FirstOrDefault(tab => tab.Target.Browser == browserName && tab.Current && tab.Focused)
                ?? tabs.FirstOrDefault(tab => tab.Target.Browser == browserName && tab.Current);

            list.Children.Clear();
            choices.Clear();
            AddHeading("Browser tabs");
            if (tabs.Count == 0)
            {
                var note = new DockPanel();
                var connect = ui.Button("Connect Browser", () => app.ShowMain("Browser"), ghost: true);
                DockPanel.SetDock(connect, Dock.Right);
                note.Children.Add(connect);
                note.Children.Add(ui.Text(app.Browser.Connected > 0 ? "No open web tabs" : "Connect Chrome or Edge to list tabs.", 12, ui.Muted, wrap: true));
                Ui.Add(list, note, 0, 0, 0, 13);
            }
            foreach (var tab in tabs.OrderBy(tab => tab != currentTab).ThenBy(tab => tab.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                var sub = tab.Target.Browser + " · " + new Uri(tab.Target.Origin).Host + (tab.Discarded ? " · Suspended" : !tab.Permitted ? " · Site access needed" : "");
                var icon = windows.FirstOrDefault(item => item.App?.ProcessName.Equals(tab.Target.Browser == "Chrome" ? "chrome" : "msedge", StringComparison.OrdinalIgnoreCase) == true).App;
                Row(new(tab.Title, sub, Tab: tab, App: icon), tab == currentTab, preselected);
            }

            AddHeading("Applications");
            foreach (var (window, info) in windows.OrderBy(item => item.Window.Handle != foreground)
                .ThenBy(item => item.Window.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                if (info is null) continue;
                if (info.Kind == TargetKind.Browser &&
                    tabs.Any(tab => (tab.Target.Browser == "Chrome" && info.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase)) ||
                        (tab.Target.Browser == "Edge" && info.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)))) continue;
                var label = info.Kind == TargetKind.Browser ? "Visible browser window" : DesktopTargets.Label(info);
                Row(new(SourceSafety.Clip(window.Title.Trim(), 100), label, window, App: info), currentTab is null && window.Handle == foreground, preselected);
            }
            if (choices.Count == 0) list.Children.Add(ui.Text("Open an application or browser tab first.", 13, ui.Muted));
            UpdateAction();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!closed) notice.Text = "WATCH could not list sources. Try Refresh."; }
        finally { loading = false; }
    }

    private void AddHeading(string label) => Ui.Add(list, ui.Text(label, 12, ui.Muted, true), 0, 5, 0, 7);

    private void Row(SourceChoice choice, bool isCurrent, HashSet<string> preselected)
    {
        var already = app.AlreadyWatching(choice);
        var check = ui.Check(choice.Title, !already && (preselected.Contains(Identity(choice)) || isCurrent));
        check.IsEnabled = !already;
        AutomationProperties.SetName(check, choice.Title);
        var text = new StackPanel();
        text.Children.Add(ui.Text(choice.Title, 13, ui.Ink, true));
        Ui.Add(text, ui.Text(already ? "Already watching" : choice.Subtitle, 11, ui.Muted), 0, 3);
        var item = new DockPanel { Margin = new Thickness(5, 2, 0, 2) };
        var icon = CompactWindow.IconFor(ui, choice.App, choice.Tab is not null);
        DockPanel.SetDock(icon, Dock.Left);
        Ui.Add(item, icon, 0, 0, 9);
        item.Children.Add(text);
        check.Content = item;
        check.Margin = new Thickness(0, 3, 0, 3);
        check.Checked += (_, _) => UpdateAction();
        check.Unchecked += (_, _) => UpdateAction();
        choices[choice] = check;
        list.Children.Add(check);
        list.Children.Add(ui.Divider());
    }

    private static string Identity(SourceChoice choice) => choice.Tab is { } tab
        ? tab.Target.Session + "/" + tab.Target.Id : "window/" + choice.Window?.Handle.ToInt64();

    private void UpdateAction()
    {
        var picked = choices.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToArray();
        start.IsEnabled = picked.Length > 0 && picked.Length <= 50;
        notice.Text = picked.Any(choice => choice.Tab?.Permitted == false)
            ? "After starting, use the WATCH extension to allow site access."
            : picked.Length > 50 ? "Select up to 50 sources." : picked.Length > 1 ? $"{picked.Length} selected" : "";
    }

    private async Task Submit()
    {
        if (!start.IsEnabled) return;
        start.IsEnabled = false;
        var selected = choices.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToArray();
        Hide();
        try { await app.StartSources(selected, stop.Token); Close(); }
        catch (OperationCanceledException) { Close(); }
        catch (Exception error)
        {
            Show();
            Activate();
            notice.Text = error is SourceException or ArgumentException ? error.Message : "WATCH could not start these watches.";
            start.IsEnabled = true;
        }
    }
}
