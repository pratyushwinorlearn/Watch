using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal sealed record AppSettings(string Theme = "System", bool ShowIsland = true, bool Topmost = true,
    bool HoverExpand = false, bool HideFullscreen = true, bool Glass = true, double Scale = 1, double Tint = .30,
    string Monitor = "", int? IslandX = null, int? IslandY = null, bool MinimizeToTray = true,
    int RetentionDays = 30, int DefaultInterval = 30, string OpenShortcut = "Ctrl+Shift+W", string VisualShortcut = "Ctrl+Shift+Alt+W");

internal sealed partial class WatchApp : Application, IDesktopNotifications
{
    private readonly string directory;
    private readonly bool isolated;
    private readonly bool startHidden;
    private readonly bool registerTestShortcuts;
    private readonly HttpClient http = RemoteSources.Client();
    private Dashboard? dashboard;
    private Island? island;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private HwndSource? messageWindow;
    private DispatcherTimer? timer;
    private FileSubscriptions? subscriptions;
    private NotificationDispatcher? notifications;
    private bool exiting;
    private bool selecting;
    private volatile bool previewing;
    private nint editorHandle;
    private volatile bool locked;
    private DateTimeOffset lastTrim;
    private DateTimeOffset lastSubscriptions;
    private DispatcherOperation? pendingRefresh;
    private bool toastRegistered;

    public WatchStore Store { get; private set; } = null!;
    public Scheduler Scheduler { get; private set; } = null!;
    public ISecretStore Secrets { get; private set; } = null!;
    public IWatchDraftProvider Ai { get; private set; } = null!;
    public AppSettings Preferences { get; private set; } = new();
    public NotificationSettings NotificationPreferences { get; private set; } = new();
    public Ui Palette { get; private set; } = new(false);
    public IReadOnlyList<WatchEntry> Entries { get; private set; } = [];
    public string? ShortcutStatus { get; private set; }
    public string? EngineStatus { get; private set; }
    public bool IsExiting => exiting;
    public bool IsolatedProfile => isolated;
    public string DataDirectory => directory;

    private WatchApp(string directory, bool isolated, bool startHidden, bool registerTestShortcuts)
    {
        this.directory = directory;
        this.isolated = isolated;
        this.startHidden = startHidden;
        this.registerTestShortcuts = registerTestShortcuts;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WATCH");
        var index = Array.IndexOf(args, "--data-dir");
        var isolated = index >= 0;
        if (isolated && index + 1 >= args.Length) return 2;
        if (isolated) data = Path.GetFullPath(args[index + 1]);
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..24];
        using var mutex = new Mutex(true, "Local\\WATCH-" + identity, out var acquired);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WATCH-Open-" + identity);
        if (!acquired) { activate.Set(); return 0; }

        Native.SetCurrentProcessExplicitAppUserModelID(Native.AppId);
        var app = new WatchApp(data, isolated, !args.Contains("--dashboard"), args.Contains("--register-shortcuts"));
        var registration = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => app.Dispatcher.InvokeAsync(() =>
        {
            if (app.dashboard is not null) app.ShowDashboard();
        }), null, -1, false);
        try { return app.Run(); }
        finally { registration.Unregister(null); }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            Store = new WatchStore(Path.Combine(directory, "watch.db"));
            Secrets = new Credentials(Path.Combine(directory, "credentials"));
            Preferences = Store.Settings("app", new AppSettings());
            NotificationPreferences = Store.Settings("notifications", new NotificationSettings());
            UpdatePalette();
            Ai = new OpenAiCompatibleProvider(http, Secrets);
            quickSources = new QuickSources(() => locked || selecting || draggingSelection);
            Scheduler = new Scheduler(Store, [
                new FileSources(), new SystemSources(), new RemoteSources(http, Secrets),
                new VisualSources(bounds => Native.Covers(island?.Handle ?? 0, bounds) ||
                    (!previewing && (Native.Covers(dashboard?.Handle ?? 0, bounds) || Native.Covers(editorHandle, bounds))),
                    () => locked || selecting || draggingSelection, quickSources)
            ]);
            Scheduler.Updated += QueueRefresh;
            Scheduler.Faulted += message => Dispatcher.InvokeAsync(() => { EngineStatus = message; QueueRefresh(); });
            subscriptions = new FileSubscriptions(Scheduler);
            notifications = new NotificationDispatcher(Store, http, Secrets, this, () => NotificationPreferences);
            notifications.Updated += QueueRefresh;
            dashboard = new Dashboard(this);
            MainWindow = dashboard;
            island = new Island(this);
            InstallTray();
            InstallShortcuts();
            Refresh();
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            SystemEvents.SessionSwitch += SessionChanged;
            SystemEvents.UserPreferenceChanged += UserPreferencesChanged;
            timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher);
            timer.Start();
            if (!startHidden) ShowDashboard();
            island.ApplyVisibility();
            Scheduler.Start();
            notifications.Start();
        }
        catch (Exception error)
        {
            var detail = error is Microsoft.Data.Sqlite.SqliteException or InvalidDataException
                ? "The database could not be opened. Your files were preserved. Move or repair the database before restarting."
                : "Windows could not start WATCH.";
            MessageBox.Show(detail + "\n\nData folder\n" + directory + "\n\n" + error.GetType().Name, "WATCH startup", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void QueueRefresh()
    {
        Dispatcher.InvokeAsync(() => {
            if (exiting || pendingRefresh?.Status == DispatcherOperationStatus.Pending) return;
            pendingRefresh = Dispatcher.InvokeAsync(() => Refresh(), DispatcherPriority.Background);
        });
    }

    public void Refresh(bool synchronize = false)
    {
        if (exiting) return;
        try
        {
            Entries = Store.List();
            if (synchronize || DateTimeOffset.UtcNow - lastSubscriptions > TimeSpan.FromSeconds(30))
            {
                subscriptions?.Synchronize(Entries);
                lastSubscriptions = DateTimeOffset.UtcNow;
            }
            dashboard?.UpdateData();
            island?.UpdateData();
        }
        catch (Exception) { EngineStatus = "WATCH could not read local monitoring data."; }
    }

    private void Tick()
    {
        island?.ApplyVisibility();
        if (DateTimeOffset.UtcNow - lastTrim > TimeSpan.FromHours(24))
        {
            lastTrim = DateTimeOffset.UtcNow;
            var cutoff = lastTrim.AddDays(-Math.Clamp(Preferences.RetentionDays, 1, 365));
            _ = Task.Run(() =>
            {
                try { Store.Trim(cutoff); }
                catch (Exception) { }
            });
        }
        if (DateTimeOffset.UtcNow - lastSubscriptions > TimeSpan.FromSeconds(30)) Refresh(true);
    }

    public void SavePreferences(AppSettings value)
    {
        var previous = Preferences;
        Store.Settings("app", value, save: true);
        Preferences = value;
        if (previous.Theme != value.Theme)
        {
            UpdatePalette();
            dashboard?.Rebuild();
        }
        if (previous.OpenShortcut != value.OpenShortcut || previous.VisualShortcut != value.VisualShortcut)
            RegisterShortcuts();
        island?.ApplyPreferences(previous);
        dashboard?.UpdateFooter();
    }

    public void SaveNotificationPreferences(NotificationSettings value)
    {
        Store.Settings("notifications", value, save: true);
        NotificationPreferences = value;
    }

    public void ShowDashboard(string? section = null)
    {
        if (dashboard is null || exiting) return;
        if (!dashboard.IsVisible) dashboard.Show();
        if (dashboard.WindowState == WindowState.Minimized) dashboard.WindowState = WindowState.Normal;
        dashboard.Activate();
        if (section is not null) dashboard.Navigate(section);
        else dashboard.UpdateData();
    }

    public void Edit(WatchConfig? config = null, SourceKind? preferred = null, bool draft = false)
    {
        if (exiting || dashboard is null || dashboard.IsEditorOpen) return;
        ShowDashboard();
        var editor = new WatchEditor(this, config, preferred, draft);
        if (!isolated) editor.Owner = dashboard;
        dashboard.IsEditorOpen = true;
        editor.SourceInitialized += (_, _) => editorHandle = new WindowInteropHelper(editor).Handle;
        try { editor.ShowDialog(); }
        finally { dashboard.IsEditorOpen = false; editorHandle = 0; }
        if (editor.Saved)
        {
            ShowDashboard("All Watches");
            Refresh(true);
        }
    }

    public (CaptureRegion Region, string Signature)? PickRegion(Window editor)
    {
        if (selecting) return null;
        selecting = true;
        var wasVisible = dashboard?.IsVisible == true;
        try
        {
            editor.Opacity = 0;
            if (wasVisible) dashboard!.Opacity = 0;
            island?.Hide();
            var picker = new RegionPicker { Owner = editor };
            if (picker.ShowDialog() == true && picker.Selected is { } region)
                return (region, picker.DisplaySignature);
            return null;
        }
        finally
        {
            selecting = false;
            if (wasVisible) dashboard!.Opacity = 1;
            editor.Opacity = 1;
            editor.Activate();
            island?.ApplyVisibility();
        }
    }

    public async Task<Observation> Preview(WatchConfig config, Window editor, CancellationToken token, string? previewSecret)
    {
        if (config.Source.Kind != SourceKind.Screen) return await Scheduler.Test(config, token, previewSecret);
        previewing = true;
        var wasVisible = dashboard?.IsVisible == true;
        editor.Opacity = 0;
        if (wasVisible) dashboard!.Opacity = 0;
        island?.Hide();
        try
        {
            await Task.Delay(240, token);
            return await Scheduler.Test(config, token);
        }
        finally
        {
            previewing = false;
            if (wasVisible) dashboard!.Opacity = 1;
            editor.Opacity = 1;
            island?.ApplyVisibility();
        }
    }

    public void Pause(Guid id, bool pause)
    {
        Store.Pause(id, pause);
        Scheduler.Cancel(id);
        Refresh(true);
    }

    public void PauseAll(bool pause)
    {
        Store.PauseAll(pause);
        if (pause)
        {
            foreach (var entry in Entries) Scheduler.Cancel(entry.Config.Id);
            island?.DismissAll();
        }
        Refresh(true);
    }

    public void Delete(Guid id)
    {
        Store.Delete(id);
        Scheduler.Cancel(id);
        Secrets.Delete("watch-" + id);
        Refresh(true);
    }

    public void Open(WatchEntry entry)
    {
        if (OpenSelected(entry)) return;
        var config = entry.Config;
        var link = entry.Status.Current?.Link ?? (config.Source.Kind == SourceKind.GitHub
            ? "https://github.com/" + config.Source.Target : config.Source.Target);
        OpenSource(link, config.Source.Kind);
    }

    public void OpenSource(string? link, SourceKind kind)
    {
        try { Native.Open(link, kind); }
        catch (Exception) { MessageBox.Show("WATCH could not open this source.", "WATCH", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    public void ManageIsland() => SavePreferences(Preferences with { ShowIsland = !Preferences.ShowIsland });
    public bool IslandAllowed => !exiting && !selecting && !previewing && !locked &&
        picker is null && quickToolbar is null && !draggingSelection && Preferences.ShowIsland;
    public nint DashboardHandle => dashboard?.Handle ?? 0;

    public Task<string> TestNotification(Channel channel) => notifications!.Test(channel, NotificationPreferences);

    async Task<string> IDesktopNotifications.Send(Channel channel, WatchEvent evt, CancellationToken token) =>
        await Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            switch (channel)
            {
                case Channel.Island:
                    if (island is null || !Preferences.ShowIsland) throw new SourceException("The island is hidden.", unavailable: false);
                    return island.Notify(evt) ? "Queued for the island." : "Grouped in the island and available in History.";
                case Channel.Windows:
                    if (isolated) throw new SourceException("Windows notification identity is disabled in an isolated profile.", unavailable: false);
                    try { Native.Toast(evt, !toastRegistered); toastRegistered = true; return "Submitted to Windows notifications."; }
                    catch (Exception error) when (error is not SourceException)
                    {
                        tray?.ShowBalloonTip(7000, evt.Title ?? evt.Name, evt.Summary, Forms.ToolTipIcon.Info);
                        return "Submitted through the Windows tray fallback.";
                    }
                case Channel.Sound:
                    System.Media.SystemSounds.Asterisk.Play();
                    return "Played the Windows notification sound.";
                default: throw new ArgumentOutOfRangeException(nameof(channel));
            }
        }, DispatcherPriority.Normal, token);

    private void InstallTray()
    {
        using var iconResource = GetResourceStream(new Uri("pack://application:,,,/Assets/Watch.ico"))?.Stream;
        trayIcon = iconResource is null ? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone() : new System.Drawing.Icon(iconResource);
        var menu = new Forms.ContextMenuStrip();
        Item("Select something to watch", () => _ = SelectQuick());
        Item("Open dashboard", () => ShowDashboard());
        Item("Advanced watch", () => Edit());
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item("Pause all watches", () => PauseAll(true));
        Item("Resume all watches", () => PauseAll(false));
        Item("Stop all watches", () => StopWatch(null));
        Item("Show or hide island", ManageIsland);
        Item("Settings", () => ShowDashboard("Settings"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item("Exit WATCH", () => _ = Quit());
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "WATCH · Monitor", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => Dispatcher.InvokeAsync(() => ShowDashboard());
        tray.BalloonTipClicked += (_, _) => Dispatcher.InvokeAsync(() => ShowDashboard("History"));
        void Item(string label, Action action) => menu.Items.Add(label, null, (_, _) => Dispatcher.InvokeAsync(action));
    }

    private void InstallShortcuts()
    {
        messageWindow = new HwndSource(new HwndSourceParameters("WATCH hotkeys") { ParentWindow = new nint(-3) });
        messageWindow.AddHook((nint handle, int message, nint wParam, nint lParam, ref bool handled) =>
        {
            if (message != 0x0312) return 0;
            handled = true;
            Dispatcher.InvokeAsync(() =>
            {
                if (wParam == 1) ShowDashboard();
                else if (wParam == 2) _ = SelectQuick();
            });
            return 0;
        });
        RegisterShortcuts();
    }

    private void RegisterShortcuts()
    {
        if (messageWindow is null || (isolated && !registerTestShortcuts)) return;
        Native.UnregisterHotKey(messageWindow.Handle, 1);
        Native.UnregisterHotKey(messageWindow.Handle, 2);
        var open = Native.Hotkey(messageWindow.Handle, 1, Preferences.OpenShortcut);
        var visual = Native.Hotkey(messageWindow.Handle, 2, Preferences.VisualShortcut);
        ShortcutStatus = open && visual ? null : "One or more shortcuts are invalid or used by another application.";
    }

    public async Task Quit()
    {
        if (exiting) return;
        exiting = true;
        CancelQuickSelection();
        timer?.Stop();
        dashboard?.Hide();
        island?.Hide();
        tray?.Dispose();
        subscriptions?.Dispose();
        if (notifications is not null) await notifications.DisposeAsync();
        await Scheduler.DisposeAsync();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        SystemEvents.SessionSwitch -= SessionChanged;
        SystemEvents.UserPreferenceChanged -= UserPreferencesChanged;
        messageWindow?.Dispose();
        tray?.Dispose();
        trayIcon?.Dispose();
        http.Dispose();
        base.OnExit(e);
    }

    private void DisplayChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() => island?.Reposition());
    private void SessionChanged(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
        if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
    }
    private void UpdatePalette() => Palette = new(Preferences.Theme == "Dark" || (Preferences.Theme == "System" && Native.SystemDark), SystemParameters.HighContrast);
    private void UserPreferencesChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        var previous = Palette;
        UpdatePalette();
        if (Palette.Dark != previous.Dark || Palette.HighContrast != previous.HighContrast) dashboard?.Rebuild();
        island?.ApplyPreferences(Preferences with { Theme = "" });
    });
}

