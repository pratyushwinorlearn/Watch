using System.Net.Http;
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
    private readonly bool startPicker;
    private readonly bool registerTestShortcuts;
    private readonly string shortcutScope;
    private readonly SemaphoreSlim shortcutUpdates = new(1, 1);
    private readonly HttpClient http = RemoteSources.Client();
    private CompactWindow? mainWindow;
    private Island? island;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private HwndSource? messageWindow;
    private DispatcherTimer? timer;
    private FileSubscriptions? subscriptions;
    private NotificationDispatcher? notifications;
    private bool exiting;
    private volatile bool locked;
    private DateTimeOffset lastTrim;
    private DateTimeOffset lastSubscriptions;
    private DispatcherOperation? pendingRefresh;
    private bool toastRegistered;

    public WatchStore Store { get; private set; } = null!;
    public Scheduler Scheduler { get; private set; } = null!;
    public ISecretStore Secrets { get; private set; } = null!;
    public BrowserBridge Browser { get; private set; } = null!;
    public AppSettings Preferences { get; private set; } = new();
    public NotificationSettings NotificationPreferences { get; private set; } = new();
    public Ui Palette { get; private set; } = new(false);
    public IReadOnlyList<WatchEntry> Entries { get; private set; } = [];
    public string? ShortcutStatus { get; private set; }
    public event Action? ShortcutChanged;
    public string? EngineStatus { get; private set; }
    public bool IsExiting => exiting;
    public bool IsolatedProfile => isolated;
    public string DataDirectory => directory;

    private WatchApp(string directory, bool isolated, bool startHidden, bool startPicker, bool registerTestShortcuts)
    {
        this.directory = directory;
        this.isolated = isolated;
        this.startHidden = startHidden;
        this.startPicker = startPicker;
        this.registerTestShortcuts = registerTestShortcuts;
        shortcutScope = ShortcutLauncher.Scope(directory);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && NativeBrowserHost.Recognizes(args[0]))
            return NativeBrowserHost.Run(args).GetAwaiter().GetResult();
        if (args.Length == 2 && args[0] == "--open-watch")
            return NativeBrowserHost.OpenNotification(args[1]).GetAwaiter().GetResult();
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WATCH");
        var index = Array.IndexOf(args, "--data-dir");
        var isolated = index >= 0;
        if (isolated && index + 1 >= args.Length) return 2;
        if (isolated) data = Path.GetFullPath(args[index + 1]);
        if (isolated && args.Contains("--register-test-browser")) { NativeBrowserHost.Register(data, true); return 0; }
        if (isolated && args.Contains("--unregister-test-browser")) { NativeBrowserHost.Unregister(data, true); return 0; }
        if (args.Contains(ShortcutLauncher.Mode))
        {
            var binding = Array.IndexOf(args, "--binding");
            if (binding < 0 || binding + 1 >= args.Length) return 2;
            return ShortcutLauncher.Run(data, isolated, args[binding + 1]);
        }
        var identity = ShortcutLauncher.Scope(data);
        var openPicker = args.Contains(ShortcutLauncher.AddWatch);
        using var mutex = new Mutex(true, "Local\\WATCH-" + identity, out var acquired);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ShortcutLauncher.EventName(identity, "Open"));
        using var add = new EventWaitHandle(false, EventResetMode.AutoReset, ShortcutLauncher.EventName(identity, "Add"));
        if (!acquired) { (openPicker ? add : activate).Set(); return 0; }

        Native.SetCurrentProcessExplicitAppUserModelID(Native.AppId);
        var app = new WatchApp(data, isolated, args.Contains("--tray") || openPicker, openPicker, args.Contains("--register-shortcuts"));
        var registration = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => app.Dispatcher.InvokeAsync(() =>
        {
            if (app.mainWindow is not null) app.ShowMain();
        }), null, -1, false);
        var addRegistration = ThreadPool.RegisterWaitForSingleObject(add, (_, _) => app.Dispatcher.InvokeAsync(() =>
        {
            if (app.mainWindow is not null) app.AddWatch(current: true);
        }), null, -1, false);
        try { return app.Run(); }
        finally { registration.Unregister(null); addRegistration.Unregister(null); }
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
            Browser = new BrowserBridge(isolated);
            Browser.Changed += QueueRefresh;
            Browser.OpenRequested += id => Dispatcher.InvokeAsync(() =>
            {
                if (Store.Get(id) is { } entry) Open(entry);
            });
            Browser.Start();
            quickSources = new QuickSources(() => locked || draggingSelection);
            Scheduler = new Scheduler(Store, [
                new FileSources(), new SystemSources(), new RemoteSources(http, Secrets), Browser,
                new VisualSources(bounds => Native.Covers(island?.Handle ?? 0, bounds) || Native.Covers(mainWindow?.Handle ?? 0, bounds),
                    () => locked || draggingSelection, quickSources)
            ]);
            Scheduler.Updated += QueueRefresh;
            Scheduler.Faulted += message => Dispatcher.InvokeAsync(() => { EngineStatus = message; QueueRefresh(); });
            subscriptions = new FileSubscriptions(Scheduler);
            notifications = new NotificationDispatcher(Store, http, Secrets, this, () => NotificationPreferences);
            notifications.Updated += QueueRefresh;
            mainWindow = new CompactWindow(this);
            MainWindow = mainWindow;
            island = new Island(this);
            InstallTray();
            InstallShortcuts();
            Refresh();
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            SystemEvents.SessionSwitch += SessionChanged;
            SystemEvents.UserPreferenceChanged += UserPreferencesChanged;
            timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher);
            timer.Start();
            if (!startHidden) ShowMain();
            island.ApplyVisibility();
            Scheduler.Start();
            notifications.Start();
            if (startPicker) AddWatch(current: true);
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
            mainWindow?.UpdateData();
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
            mainWindow?.Rebuild();
        }
        if (previous.Glass != value.Glass || previous.Theme != value.Theme)
            foreach (var window in Windows.OfType<GlassWindow>()) window.RefreshGlass();
        if (previous.OpenShortcut != value.OpenShortcut || previous.VisualShortcut != value.VisualShortcut)
            _ = ConfigureShortcuts(restartLauncher: previous.OpenShortcut != value.OpenShortcut);
        island?.ApplyPreferences(previous);
        mainWindow?.UpdateFooter();
    }

    public void SaveNotificationPreferences(NotificationSettings value)
    {
        Store.Settings("notifications", value, save: true);
        NotificationPreferences = value;
        mainWindow?.UpdateFooter();
    }

    public void ShowMain(string? section = null)
    {
        if (mainWindow is null || exiting) return;
        if (!mainWindow.IsVisible) mainWindow.Show();
        if (mainWindow.WindowState == WindowState.Minimized) mainWindow.WindowState = WindowState.Normal;
        mainWindow.Activate();
        mainWindow.UpdateData();
        if (section == "Settings") mainWindow.ShowSettings();
        else if (section == "History") mainWindow.ShowHistory();
        else if (section == "Browser") mainWindow.ShowBrowser();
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
        if (BrowserTabTarget.From(entry.Config.Source) is { } tab) { _ = OpenTab(tab); return; }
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
    public bool IslandAllowed => !exiting && !locked &&
        picker is null && quickToolbar is null && !draggingSelection && Preferences.ShowIsland;
    public nint MainHandle => mainWindow?.Handle ?? 0;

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
        Item("Open WATCH", () => ShowMain());
        Item("Add Watch", () => AddWatch());
        Item("Watch a screen region", () => _ = SelectQuick());
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item("Pause all watches", () => PauseAll(true));
        Item("Resume all watches", () => PauseAll(false));
        Item("Stop all watches", () => StopWatch(null));
        Item("Show or hide island", ManageIsland);
        Item("Settings", () => ShowMain("Settings"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item("Exit WATCH", () => _ = Quit());
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "WATCH · Monitor", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => Dispatcher.InvokeAsync(() => ShowMain());
        tray.BalloonTipClicked += (_, _) => Dispatcher.InvokeAsync(() => ShowMain("History"));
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
                if (wParam == 1) AddWatch(current: true);
                else if (wParam == 2) _ = SelectQuick();
            });
            return 0;
        });
        _ = ConfigureShortcuts();
    }

    public async Task<bool> ConfigureShortcuts(bool? launcherEnabled = null, bool restartLauncher = false)
    {
        if (messageWindow is null || (isolated && !registerTestShortcuts)) return false;
        await shortcutUpdates.WaitAsync();
        try
        {
            if (exiting) return false;
            var handle = messageWindow.Handle;
            var enabled = !isolated && (launcherEnabled ?? Native.LauncherEnabled());
            if (!isolated && (launcherEnabled.HasValue || enabled && restartLauncher))
                Native.SetLauncherStartup(enabled, Preferences.OpenShortcut);

            Native.UnregisterHotKey(handle, 1);
            Native.UnregisterHotKey(handle, 2);
            if (!isolated && (launcherEnabled.HasValue || enabled && restartLauncher))
            {
                if (!await ShortcutLauncher.Stop(shortcutScope))
                {
                    ShortcutStatus = "The existing shortcut launcher did not stop. Try again.";
                    return false;
                }
            }
            var launcherReady = ShortcutLauncher.IsReady(shortcutScope);
            if (enabled && !launcherReady) launcherReady = await ShortcutLauncher.Start(shortcutScope, Preferences.OpenShortcut);
            if (exiting) return false;
            var open = launcherReady || Native.Hotkey(handle, 1, Preferences.OpenShortcut);
            var visual = Native.Hotkey(handle, 2, Preferences.VisualShortcut);
            ShortcutStatus = enabled && !launcherReady ? "The shortcut launcher could not register this key. Try a different shortcut."
                : open && visual ? null : "One or more shortcuts are invalid or used by another application.";
            return enabled ? launcherReady : open;
        }
        catch (Exception error)
        {
            ShortcutStatus = error is ArgumentException ? error.Message : "Windows could not update the WATCH shortcut.";
            return false;
        }
        finally
        {
            shortcutUpdates.Release();
            ShortcutChanged?.Invoke();
        }
    }

    public async Task Quit()
    {
        if (exiting) return;
        exiting = true;
        CancelQuickSelection();
        timer?.Stop();
        mainWindow?.Hide();
        island?.Hide();
        tray?.Dispose();
        subscriptions?.Dispose();
        if (notifications is not null) await notifications.DisposeAsync();
        await Scheduler.DisposeAsync();
        await Browser.DisposeAsync();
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
        if (Palette.Dark != previous.Dark || Palette.HighContrast != previous.HighContrast) mainWindow?.Rebuild();
        foreach (var window in Windows.OfType<GlassWindow>()) window.RefreshGlass();
        island?.ApplyPreferences(Preferences with { Theme = "" });
    });
}

