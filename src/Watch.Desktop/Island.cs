using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal sealed class Island : Window
{
    private readonly WatchApp app;
    private readonly Border frame = new() { BorderThickness = new Thickness(1) };
    private readonly StackPanel surface = new();
    private readonly ContentControl summary = new();
    private readonly StackPanel body = new();
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer hoverTimer;
    private readonly Queue<WatchEvent> events = new();
    private WatchEvent? current;
    private string? startedWatch;
    private DateTimeOffset startedUntil;
    private int grouped;
    private bool expanded;
    private bool glass;
    private bool dragging;
    private Point? dragStart;
    private DateTimeOffset collapseAt;
    private Forms.Screen? currentScreen;
    private string headerKey = "";
    private double targetWidth;
    private double targetHeight;
    public nint Handle => new WindowInteropHelper(this).Handle;
    private Ui Ui => app.Palette;

    public Island(WatchApp app)
    {
        this.app = app;
        Title = "WATCH Island";
        Width = 224;
        Height = 42;
        MinWidth = 148;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = app.IsolatedProfile;
        ShowActivated = false;
        Topmost = app.Preferences.Topmost;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        frame.Child = surface;
        frame.ClipToBounds = true;
        surface.Children.Add(summary);
        surface.Children.Add(body);
        body.Visibility = Visibility.Collapsed;
        Content = frame;
        SourceInitialized += (_, _) =>
        {
            if (!app.IsolatedProfile) Native.Exclude(Handle);
            ApplyMaterial();
            Reposition();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Dismiss(); SetExpanded(false); e.Handled = true; }
        };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Reposition);
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher);
        timer.Stop();
        hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        hoverTimer.Tick += (_, _) =>
        {
            hoverTimer.Stop();
            if (app.Preferences.HoverExpand && current is null) SetExpanded(IsMouseOver);
        };
        MouseEnter += (_, _) => { if (app.Preferences.HoverExpand) hoverTimer.Start(); };
        MouseLeave += (_, _) => { if (app.Preferences.HoverExpand && current is null && !IsKeyboardFocusWithin) hoverTimer.Start(); };
        Closing += (_, e) =>
        {
            if (!app.IsExiting) { e.Cancel = true; app.ManageIsland(); }
        };
        UpdateData();
        Resize(false);
    }

    public void ApplyPreferences(AppSettings previous)
    {
        if (Handle != 0)
        {
            Native.Pin(Handle, app.Preferences.Topmost);
            ApplyMaterial();
        }
        Topmost = app.Preferences.Topmost;
        if (previous.Monitor != app.Preferences.Monitor || previous.IslandX != app.Preferences.IslandX ||
            previous.IslandY != app.Preferences.IslandY || previous.Scale != app.Preferences.Scale) Reposition();
        headerKey = "";
        UpdateData();
        Resize(false);
        ApplyVisibility();
    }

    private void ApplyMaterial()
    {
        glass = Native.Glass(Handle, Ui.Dark, app.Preferences.Glass);
        if (PresentationSource.FromVisual(this) is HwndSource source && source.CompositionTarget is { } composition)
            composition.BackgroundColor = glass ? Colors.Transparent : Ui.Dark ? Color.FromRgb(25, 25, 25) : Colors.WhiteSmoke;
        var tint = (byte)Math.Round(Math.Clamp(app.Preferences.Tint, .15, .75) * 255);
        var value = Ui.Dark ? (byte)16 : (byte)255;
        frame.Background = glass ? new SolidColorBrush(Color.FromArgb(tint, value, value, value)) : Ui.Panel;
        frame.BorderBrush = glass
            ? new SolidColorBrush(Ui.Dark ? Color.FromArgb(65, 255, 255, 255) : Color.FromArgb(35, 0, 0, 0))
            : Ui.Line;
    }

    public void ApplyVisibility()
    {
        var screen = currentScreen ?? SelectScreen();
        if (!app.IslandAllowed || (app.Preferences.HideFullscreen && Native.IsFullScreen(screen, Handle, app.MainHandle)))
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible)
        {
            Show();
            Reposition();
        }
    }

    private Forms.Screen SelectScreen()
    {
        var prefs = app.Preferences;
        return Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == prefs.Monitor)
            ?? Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
    }

    public void Reposition()
    {
        currentScreen = SelectScreen();
        if (Handle == 0) return;
        var pref = app.Preferences;
        var area = currentScreen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = (int)Math.Ceiling((targetWidth > 0 ? targetWidth : Width) * dpi.DpiScaleX);
        var height = (int)Math.Ceiling((targetHeight > 0 ? targetHeight : Height) * dpi.DpiScaleY);
        var minX = area.Left + 3;
        var minY = area.Top + 3;
        var left = pref.IslandX ?? (area.Left + (area.Width - width) / 2);
        var top = pref.IslandY ?? (area.Top + (int)(12 * dpi.DpiScaleY));
        Native.Position(Handle, Math.Clamp(left, minX, Math.Max(minX, area.Right - width - 3)),
            Math.Clamp(top, minY, Math.Max(minY, area.Bottom - height - 3)));
    }

    private void Resize(bool animate)
    {
        var scale = Math.Clamp(app.Preferences.Scale, .8, 1.5);
        surface.LayoutTransform = new ScaleTransform(scale, scale);
        var width = (expanded ? 402 : startedWatch is not null ? 310 : 224) * scale;
        var height = (expanded ? 42 + Math.Min(398, MeasureBody()) : 42) * scale + 2;
        if (Math.Abs(width - targetWidth) < .25 && Math.Abs(height - targetHeight) < .25) return;
        targetWidth = width;
        targetHeight = height;
        if (animate && Ui.Motion && IsVisible)
        {
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = new Duration(TimeSpan.FromMilliseconds(205));
            BeginAnimation(WidthProperty, new DoubleAnimation(ActualWidth, width, duration) { EasingFunction = easing });
            BeginAnimation(HeightProperty, new DoubleAnimation(ActualHeight, height, duration) { EasingFunction = easing });
        }
        else
        {
            BeginAnimation(WidthProperty, null);
            BeginAnimation(HeightProperty, null);
            Width = width;
            Height = height;
        }
        Reposition();
    }

    private double MeasureBody()
    {
        body.Measure(new Size(398, double.PositiveInfinity));
        return body.DesiredSize.Height;
    }

    public void UpdateData()
    {
        var active = app.Entries.Count(item => item.Status.Enabled);
        var scans = app.Entries.Count(item => item.Config.Source.Kind == SourceKind.Screen && item.Status.Enabled);
        var label = current is not null ? "Watch alert" : startedWatch is not null ? "Watching " + startedWatch :
            active == 0 ? "Add a watch" : $"{active} watching";
        var signature = label + "/" + expanded;
        if (headerKey != signature)
        {
            headerKey = signature;
            var header = new Grid { Height = 42, Margin = Ui.Gap(12, 0, 8) };
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var brand = Ui.Horizontal();
            var logo = Ui.Icon(scans > 0 ? "display" : "eye", 17);
            logo.VerticalAlignment = VerticalAlignment.Center;
            brand.Children.Add(logo);
            Ui.Add(brand, Ui.Text("WATCH", 12, bold: true), 7);
            Ui.Cell(header, brand, 0);
            var caption = Ui.Text(label, 11, Ui.Muted);
            caption.Margin = Ui.Gap(10);
            Ui.Cell(header, caption, 1);
            var toggle = Ui.Button(expanded ? "Collapse island" : "Expand island", () => SetExpanded(!expanded),
                expanded ? "close" : "down", ghost: true, onlyIcon: true);
            Ui.Cell(header, toggle, 2);
            header.Background = Brushes.Transparent;
            header.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (toggle.IsMouseOver) return;
                dragStart = PointToScreen(e.GetPosition(this));
                dragging = false;
                header.CaptureMouse();
            };
            header.PreviewMouseMove += (_, e) =>
            {
                if (dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
                var pointer = PointToScreen(e.GetPosition(this));
                if (!dragging && (pointer - start).Length < 7) return;
                dragging = true;
                var origin = PointToScreen(new Point());
                Native.Position(Handle, (int)(origin.X + pointer.X - start.X), (int)(origin.Y + pointer.Y - start.Y));
                dragStart = pointer;
            };
            header.PreviewMouseLeftButtonUp += (_, _) =>
            {
                if (dragStart is null) return;
                dragStart = null;
                header.ReleaseMouseCapture();
                if (!dragging) { SetExpanded(!expanded); return; }
                var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
                var position = PointToScreen(new Point());
                app.SavePreferences(app.Preferences with { IslandX = (int)position.X, IslandY = (int)position.Y, Monitor = screen.DeviceName });
            };
            summary.Content = header;
        }
        if (!expanded) return;
        var focused = IsKeyboardFocusWithin;
        var hovering = IsMouseOver;
        if (focused || hovering && current is null && body.Children.Count > 0) return;
        BuildBody();
        Resize(true);
    }

    private void BuildBody()
    {
        body.Children.Clear();
        body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (!expanded) return;
        Ui.Add(body, Ui.Divider(), 12, 0, 12, 0);
        var content = new StackPanel { Margin = Ui.Gap(13, 9, 13, 10) };
        body.Children.Add(content);
        if (current is { } evt)
        {
            var accent = evt.Tone switch
            {
                EventTone.Error => Ui.Failure,
                EventTone.Success => Ui.Success,
                _ when evt.Current is "failure" or "failed" or "error" => Ui.Failure,
                _ when evt.Current is "success" or "completed" => Ui.Success,
                _ => Ui.Ink
            };
            var heading = Ui.Horizontal();
            heading.Children.Add(Ui.Icon(Ui.IconFor(evt.Source), 18, accent));
            Ui.Add(heading, Ui.Text(evt.Title ?? evt.Name, 15, bold: true), 8);
            content.Children.Add(heading);
            if (evt.Title is not null) Ui.Add(content, Ui.Text(evt.Name, 11, Ui.Muted), 0, 3);
            Ui.Add(content, Ui.Text(evt.Summary, 12, Ui.Muted, wrap: true), 0, 6);
            if (evt.Title is null && evt.Current is not null)
                Ui.Add(content, Ui.Text(SourceSafety.PublicValue(evt.Previous) + " → " + SourceSafety.PublicValue(evt.Current),
                    12, Ui.Ink, wrap: true), 0, 4);
            Ui.Add(content, Ui.Text(Ui.Time(evt.Time, "g") + (events.Count + grouped > 0 ? $"  ·  {events.Count + grouped} more" : ""), 11, Ui.Muted), 0, 6);
            var actions = Ui.Horizontal();
            var entry = app.Entries.FirstOrDefault(item => item.Config.Id == evt.WatchId);
            if (entry is not null && app.CanOpen(entry))
                Ui.Add(actions, Ui.Button("Open", () => app.Open(entry), "upRight"), 0, 0, 6);
            else if (evt.Link is not null)
                Ui.Add(actions, Ui.Button("Open", () => app.OpenSource(evt.Link,
                    evt.Source == SourceKind.Screen ? SourceKind.Website : evt.Source), "upRight"), 0, 0, 6);
            if (entry?.Status.Enabled == true) Ui.Add(actions, Ui.Button("Pause", () => { app.Pause(evt.WatchId, true); Dismiss(); }), 0, 0, 6);
            else if (entry?.Status.State == WatchState.Paused) Ui.Add(actions, Ui.Button("Resume", () => { app.Pause(evt.WatchId, false); Dismiss(); }), 0, 0, 6);
            actions.Children.Add(Ui.Button("Dismiss", Dismiss, ghost: true));
            Ui.Add(content, actions, 0, 8);
            return;
        }
        var top = Ui.Horizontal();
        Ui.Add(top, Ui.Button("Add Watch", () => app.AddWatch(), "plus", primary: true), 0, 0, 7);
        var canPause = app.Entries.Any(item => item.Status.Enabled);
        if (canPause || app.Entries.Any(item => item.Status.State == WatchState.Paused))
            Ui.Add(top, Ui.Button(canPause ? "Pause All" : "Resume All", () =>
            { app.PauseAll(canPause); BuildBody(); Resize(false); }, canPause ? "pause" : "play", ghost: true), 0, 0, 2);
        if (app.Entries.Any(item => item.Status.Enabled || item.Status.State == WatchState.Paused))
            top.Children.Add(Ui.Button("Stop all", () => app.StopWatch(null), ghost: true));
        content.Children.Add(top);
        var entries = app.Entries.Where(item => item.Status.Enabled || item.Status.State == WatchState.Paused)
            .OrderBy(item => item.Status.State == WatchState.Paused).ThenBy(item => item.Config.Name).Take(4).ToArray();
        if (entries.Length == 0)
            Ui.Add(content, Ui.Text("No watches yet", 13, Ui.Muted), 0, 12, 0, 6);
        foreach (var entry in entries)
        {
            content.Children.Add(Ui.Divider(7, 4));
            var row = new Grid();
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            details.Children.Add(Ui.Text(entry.Config.Name, 13, bold: true));
            details.Children.Add(Ui.Text(CompactWindow.WatchLabel(entry), 11,
                entry.Status.State == WatchState.Error ? Ui.Failure : Ui.Muted));
            if (entry.Config.Source.Kind == SourceKind.Training && entry.Config.Source.Mode == "Progress" && entry.Status.Current?.Number is { } progress)
                details.Children.Add(new ProgressBar { Height = 2, Foreground = Ui.Ink, Maximum = 100, Value = progress, Margin = Ui.Gap(0, 4, 16) });
            var description = new DockPanel { LastChildFill = true };
            var source = QuickSources.Read(entry.Config.Source);
            var browser = BrowserTabTarget.From(entry.Config.Source);
            var icon = CompactWindow.IconFor(Ui, source?.Window ?? CompactWindow.AppForBrowser(browser?.Browser), browser is not null);
            DockPanel.SetDock(icon, Dock.Left);
            Ui.Add(description, icon, 0, 0, 9);
            description.Children.Add(details);
            Ui.Cell(row, description, 0);
            var enabled = entry.Status.Enabled;
            var controls = Ui.Horizontal();
            if (app.CanOpen(entry))
                controls.Children.Add(Ui.Button("Open " + entry.Config.Name, () => app.Open(entry), "upRight", ghost: true, onlyIcon: true));
            controls.Children.Add(Ui.Button(enabled ? "Pause " + entry.Config.Name : "Resume " + entry.Config.Name,
                () => { app.Pause(entry.Config.Id, enabled); BuildBody(); Resize(false); }, enabled ? "pause" : "play", ghost: true, onlyIcon: true));
            controls.Children.Add(Ui.Button("Stop " + entry.Config.Name,
                () => { app.StopWatch(entry.Config.Id); BuildBody(); Resize(false); }, "stop", ghost: true, onlyIcon: true));
            Ui.Cell(row, controls, 1);
            content.Children.Add(row);
        }
        var more = app.Entries.Count(item => item.Status.Enabled || item.Status.State == WatchState.Paused) - entries.Length;
        if (more > 0) Ui.Add(content, Ui.Button($"See {more} more", () => app.ShowMain(), ghost: true), 0, 5);
        if (app.Store.Notifications(1).FirstOrDefault() is { } latest)
        {
            Ui.Add(content, Ui.Divider(), 0, 7, 0, 5);
            var line = Ui.Button($"{latest.Event.Title ?? latest.Event.Name} · {Ui.Time(latest.Event.Time, "t")}",
                () => app.ShowMain("History"), "bell", ghost: true);
            line.HorizontalContentAlignment = HorizontalAlignment.Left;
            content.Children.Add(line);
        }
    }

    private void SetExpanded(bool state)
    {
        if (state == expanded) return;
        if (!state && current is not null) DismissAll();
        expanded = state;
        BuildBody();
        UpdateData();
        Resize(true);
    }

    public bool Notify(WatchEvent evt)
    {
        if (events.Count >= 8) { grouped++; return false; }
        events.Enqueue(evt);
        if (current is null) Next();
        return true;
    }

    private void Next()
    {
        if (!events.TryDequeue(out current))
        {
            if (startedWatch is null) timer.Stop();
            grouped = 0;
            SetExpanded(false);
            return;
        }
        collapseAt = DateTimeOffset.UtcNow.AddSeconds(app.NotificationPreferences.IslandSeconds);
        expanded = true;
        BuildBody();
        UpdateData();
        Resize(true);
        ApplyVisibility();
        timer.Start();
    }

    private void Tick()
    {
        if (startedWatch is not null && DateTimeOffset.UtcNow >= startedUntil)
        {
            startedWatch = null;
            UpdateData();
            Resize(true);
            if (current is null) timer.Stop();
        }
        if (current is not null && IsVisible && !IsMouseOver && !IsKeyboardFocusWithin && DateTimeOffset.UtcNow >= collapseAt)
            Dismiss();
    }

    public void Started(string name)
    {
        startedWatch = name;
        startedUntil = DateTimeOffset.UtcNow.AddSeconds(3);
        if (current is null) SetExpanded(false);
        UpdateData();
        Resize(true);
        timer.Start();
    }

    public void Discard(Guid? id)
    {
        if (id is null) { startedWatch = null; DismissAll(); return; }
        var keep = events.Where(evt => evt.WatchId != id).ToArray();
        events.Clear();
        foreach (var evt in keep) events.Enqueue(evt);
        if (current?.WatchId == id) Dismiss();
    }

    private void Dismiss() { current = null; Next(); }

    public void DismissAll()
    {
        events.Clear();
        current = null;
        grouped = 0;
        timer.Stop();
        SetExpanded(false);
    }
}

