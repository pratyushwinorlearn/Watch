using System.Text;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Watch.Desktop;

internal sealed partial class Dashboard : Window
{
    private readonly WatchApp app;
    private readonly Dictionary<string, Button> navigation = new();
    private ContentControl main = new();
    private TextBlock footer = new();
    private TextBlock running = new();
    private StackPanel? live;
    private string section = "Overview";
    private Guid? detailId;
    private string search = "";
    private string stateFilter = "All states";
    private string sort = "Name";
    private string historyKind = "All events";
    private string historySource = "All sources";
    private string historyChannel = "All destinations";
    private Guid? historyWatch;
    private DateTime? historyDate;
    public bool IsEditorOpen { get; set; }
    public nint Handle => new WindowInteropHelper(this).Handle;
    private Ui Ui => app.Palette;

    public Dashboard(WatchApp app)
    {
        this.app = app;
        Title = "WATCH";
        Width = 1100;
        Height = 730;
        MinWidth = 870;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Ui.Font;
        UseLayoutRounding = true;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/Watch.ico"));
        SourceInitialized += (_, _) => Native.TitleTheme(Handle, Ui.Dark);
        Closing += (_, e) =>
        {
            if (app.IsExiting) return;
            e.Cancel = true;
            if (app.Preferences.MinimizeToTray) Hide();
            else _ = app.Quit();
        };
        Rebuild();
    }

    public void Rebuild()
    {
        navigation.Clear();
        Background = Ui.Canvas;
        if (Handle != 0) Native.TitleTheme(Handle, Ui.Dark);
        var root = new Grid();
        root.ColumnDefinitions.Add(new() { Width = new GridLength(214) });
        root.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var rail = new Grid { Background = Ui.Rail };
        rail.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Ui.Cell(root, new Border { Child = rail, BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Ui.Line }, 0);
        var railBody = new StackPanel { Margin = Ui.Gap(16, 24, 16) };
        Ui.Cell(rail, railBody, 0, 0);
        var brand = Ui.Horizontal();
        var brandMark = new Border { Width = 34, Height = 34, CornerRadius = new(8), Background = Ui.Ink,
            Child = Ui.Icon("eye", 20, Ui.Canvas) };
        brand.Children.Add(brandMark);
        Ui.Add(brand, Ui.Text("WATCH", 19, bold: true), 10);
        Ui.Add(railBody, brand, 5, 0, 0, 34);
        foreach (var (name, icon) in new[] { ("Overview", "overview"), ("All Watches", "list"), ("History", "history"),
            ("Integrations", "plug"), ("Notifications", "bell"), ("Settings", "settings") })
        {
            if (name == "Integrations") Ui.Add(railBody, Ui.Divider(), 5, 13, 5, 12);
            var button = Ui.Button(name, () => Navigate(name), icon, ghost: true);
            button.Height = 39;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            Ui.Add(railBody, button, 0, 0, 0, 3);
            navigation.Add(name, button);
        }
        var sideFooter = new StackPanel { Margin = Ui.Gap(20, 0, 20, 19) };
        sideFooter.Children.Add(Ui.Divider(0, 13));
        var local = Ui.Horizontal();
        local.Children.Add(Ui.Icon("display", 15, Ui.Muted));
        Ui.Add(local, Ui.Text("Local monitoring", 12, bold: true), 8);
        sideFooter.Children.Add(local);
        footer = Ui.Text("", 11, Ui.Muted);
        Ui.Add(sideFooter, footer, 23, 4);
        Ui.Cell(rail, sideFooter, 0, 1);
        main = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        Ui.Cell(root, main, 1);
        Content = root;
        Render();
    }

    public void Navigate(string destination)
    {
        detailId = null;
        section = destination;
        Render();
    }

    private void Render()
    {
        foreach (var (name, button) in navigation)
            button.Background = name == section ? Ui.Hover : Brushes.Transparent;
        live = null;
        var page = new DockPanel { LastChildFill = true };
        var bar = new Grid { Height = 56, Margin = Ui.Gap(29, 0, 29) };
        bar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var breadcrumb = Ui.Horizontal();
        breadcrumb.Children.Add(Ui.Text("Workspace", 12, Ui.Muted));
        Ui.Add(breadcrumb, Ui.Icon("right", 12, Ui.Muted), 7, 0, 8);
        breadcrumb.Children.Add(Ui.Text(detailId.HasValue ? "Watch details" : section, 12, bold: true));
        Ui.Cell(bar, breadcrumb, 0);
        running = Ui.Text("", 12, Ui.Muted);
        Ui.Cell(bar, running, 1);
        var top = new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        DockPanel.SetDock(top, Dock.Top);
        page.Children.Add(top);
        var content = new StackPanel { Margin = Ui.Gap(30, 28, 30, 28), MaxWidth = 1280 };
        page.Children.Add(Ui.Scroll(content));
        main.Content = page;
        if (detailId.HasValue) Detail(content);
        else switch (section)
        {
            case "Overview": Overview(content); break;
            case "All Watches": AllWatches(content); break;
            case "History": HistoryPage(content); break;
            case "Integrations": Integrations(content); break;
            case "Notifications": Notifications(content); break;
            case "Settings": SettingsPage(content); break;
        }
        UpdateFooter();
    }

    private void Heading(Panel page, string title, string? subtitle = null, UIElement? action = null)
    {
        var header = new Grid { Margin = Ui.Gap(0, 0, 0, 23) };
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var labels = new StackPanel();
        labels.Children.Add(Ui.Text(title, 33, bold: true, wrap: true));
        if (subtitle is not null)
            Ui.Add(labels, Ui.Text(subtitle, 14, Ui.Muted, wrap: true), 0, 6);
        Ui.Cell(header, labels, 0);
        if (action is not null)
        {
            if (action is FrameworkElement element) element.VerticalAlignment = VerticalAlignment.Center;
            Ui.Cell(header, action, 1);
        }
        page.Children.Add(header);
    }

    private void Overview(Panel page)
    {
        Heading(page, "Overview", "See what WATCH is monitoring and what changed.", Ui.Button("New watch", () => _ = app.SelectQuick(), "plus", primary: true));
        live = new StackPanel();
        page.Children.Add(live);
        DrawOverview(live);
    }

    private void DrawOverview(StackPanel region)
    {
        region.Children.Clear();
        var items = app.Entries;
        var metrics = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        var checks = new[]
        {
            ("Active watches", items.Count(entry => entry.Status.Enabled), "activity", Ui.Ink, "Active"),
            ("Triggered today", app.Store.CountHistory("Trigger", DateTimeOffset.Now.Date), "check", Ui.Success, "History"),
            ("Paused", items.Count(entry => entry.Status.State == WatchState.Paused), "pause", Ui.Ink, "Paused"),
            ("Check errors", items.Count(entry => IsError(entry.Status.State)), "warning", Ui.Failure, "Errors")
        };
        for (var index = 0; index < checks.Length; index++)
        {
            var (label, number, icon, color, destination) = checks[index];
            var metric = new StackPanel();
            var metricLabel = Ui.Horizontal();
            metricLabel.Children.Add(Ui.Icon(icon, 15, number > 0 ? color : Ui.Muted));
            Ui.Add(metricLabel, Ui.Text(label, 12, Ui.Muted), 7);
            metric.Children.Add(metricLabel);
            Ui.Add(metric, Ui.Text(number.ToString(), 24, number > 0 ? color : Ui.Ink, true), 0, 5);
            var frame = Ui.Surface(metric, 13, Ui.Panel);
            frame.ToolTip = label;
            frame.MouseLeftButtonUp += (_, _) =>
            {
                if (destination == "History") Navigate(destination);
                else { stateFilter = destination; Navigate("All Watches"); }
            };
            Ui.Add(metrics, frame, index == 0 ? 0 : 5, 0, index == checks.Length - 1 ? 0 : 5, 0);
        }
        region.Children.Add(metrics);

        var activeHeader = SectionHeader("Active watches", Ui.Button("View all", () => { stateFilter = "All states"; Navigate("All Watches"); }, "upRight", ghost: true));
        Ui.Add(region, activeHeader, 0, 22, 0, 9);
        var active = items.Where(e => e.Status.Enabled).OrderBy(e => e.Config.Name).Take(4).ToArray();
        if (active.Length == 0)
        {
            var empty = new Grid();
            empty.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            empty.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            empty.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var mark = Ui.Surface(Ui.Icon("eye", 22), 11, Ui.Panel);
            mark.VerticalAlignment = VerticalAlignment.Center;
            Ui.Cell(empty, mark, 0);
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = Ui.Gap(13, 0, 16) };
            labels.Children.Add(Ui.Text(items.Count == 0 ? "Create your first watch" : "No watches are running", 15, bold: true));
            Ui.Add(labels, Ui.Text(items.Count == 0 ? "Choose a source and set a condition to get notified." : "Resume a watch from All Watches.", 12, Ui.Muted, wrap: true), 0, 4);
            Ui.Cell(empty, labels, 1);
            Ui.Cell(empty, Ui.Button(items.Count == 0 ? "Select something" : "Manage watches",
                () => { if (items.Count == 0) _ = app.SelectQuick(); else Navigate("All Watches"); }, items.Count == 0 ? "plus" : "right"), 2);
            Ui.Add(region, Ui.Surface(empty, 17), 0, 0, 0, 0);
        }
        else
        {
            var list = new StackPanel();
            foreach (var entry in active)
            {
                if (list.Children.Count > 0) list.Children.Add(Ui.Divider());
                list.Children.Add(WatchRow(entry, compact: true));
            }
            region.Children.Add(Ui.Surface(list));
        }

        var historyHeader = SectionHeader("Recent activity", Ui.Button("View history", () => Navigate("History"), "upRight", ghost: true));
        Ui.Add(region, historyHeader, 0, 22, 0, 9);
        var listHistory = new StackPanel();
        var latest = app.Store.History(limit: 40).Where(row => row.Kind != "Check").Take(4).ToArray();
        if (latest.Length == 0)
        {
            var panel = Ui.Horizontal();
            panel.Children.Add(Ui.Icon("history", 16, Ui.Muted));
            Ui.Add(panel, Ui.Text("Watch events will appear here.", 13, Ui.Muted), 8);
            Ui.Add(listHistory, panel, 15, 17, 15, 17);
        }
        foreach (var item in latest)
        {
            if (listHistory.Children.Count > 0) listHistory.Children.Add(Ui.Divider());
            listHistory.Children.Add(HistoryRow(item));
        }
        region.Children.Add(Ui.Surface(listHistory));
    }

    private Grid SectionHeader(string title, UIElement? right = null)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Ui.Cell(header, Ui.Text(title, 17, bold: true), 0);
        if (right is not null) Ui.Cell(header, right, 1);
        return header;
    }

    private void AllWatches(Panel page)
    {
        var actions = Ui.Horizontal();
        Ui.Add(actions, Ui.Button("Advanced watch", () => app.Edit()), 0, 0, 7);
        actions.Children.Add(Ui.Button("New watch", () => _ = app.SelectQuick(), "plus", primary: true));
        Heading(page, "All Watches", "Manage sources, conditions and notifications.", actions);
        var filters = new Grid();
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(155) });
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(132) });
        var query = Ui.Input("Search watches", search);
        query.ToolTip = "Search watches by name, source or condition.";
        var queryBlock = Ui.Field("Search watches", query);
        queryBlock.Margin = Ui.Gap(0, 0, 8, 12);
        Ui.Cell(filters, queryBlock, 0);
        var state = Ui.Combo("Watch state", new[] { "All states", "Active", "Paused", "Completed", "Stopped", "Errors" }, stateFilter);
        var stateBlock = Ui.Field("State", state);
        stateBlock.Margin = Ui.Gap(0, 0, 8, 12);
        Ui.Cell(filters, stateBlock, 1);
        var sortField = Ui.Combo("Sort watches", new[] { "Name", "Source", "Last checked", "Next check" }, sort);
        Ui.Cell(filters, Ui.Field("Sort by", sortField), 2);
        page.Children.Add(filters);
        live = new StackPanel();
        page.Children.Add(Ui.Surface(live));
        query.TextChanged += (_, _) => { search = query.Text; DrawWatches(live); };
        state.SelectionChanged += (_, _) => { stateFilter = state.SelectedItem?.ToString() ?? "All states"; DrawWatches(live); };
        sortField.SelectionChanged += (_, _) => { sort = sortField.SelectedItem?.ToString() ?? "Name"; DrawWatches(live); };
        DrawWatches(live);
    }

    private void DrawWatches(StackPanel? region)
    {
        if (region is null) return;
        region.Children.Clear();
        var selected = app.Entries.Where(entry =>
            (search.Length == 0 || (entry.Config.Name + " " + SourceCatalog.For(entry.Config.Source.Kind) + " " +
                RuleNames.Get(entry.Config.Rule.Kind)).Contains(search, StringComparison.OrdinalIgnoreCase)) &&
            (stateFilter switch
            {
                "Active" => entry.Status.Enabled, "Paused" => entry.Status.State == WatchState.Paused,
                "Completed" => entry.Status.State == WatchState.Completed, "Stopped" => entry.Status.State == WatchState.Stopped,
                "Errors" => IsError(entry.Status.State), _ => true
            }));
        var entries = (sort switch
        {
            "Source" => selected.OrderBy(e => e.Config.Source.Kind).ThenBy(e => e.Config.Name),
            "Last checked" => selected.OrderByDescending(e => e.Status.Checked),
            "Next check" => selected.OrderBy(e => e.Status.Next ?? DateTimeOffset.MaxValue),
            _ => selected.OrderBy(e => e.Config.Name, StringComparer.CurrentCultureIgnoreCase)
        }).ToArray();
        var header = RowGrid(false);
        Ui.Cell(header, Ui.Text("WATCH / CONDITION", 10, Ui.Muted, true), 0);
        Ui.Cell(header, Ui.Text("STATE / VALUE", 10, Ui.Muted, true), 1);
        Ui.Cell(header, Ui.Text("LAST / NEXT CHECK", 10, Ui.Muted, true), 2);
        Ui.Cell(header, Ui.Text("DESTINATIONS", 10, Ui.Muted, true), 3);
        region.Children.Add(new Border { Background = Ui.Panel, Child = header, Padding = new Thickness(12, 10, 12, 10) });
        if (entries.Length == 0) Ui.Add(region, Ui.Text("No watches match this view.", 13, Ui.Muted), 15, 17, 15, 17);
        foreach (var entry in entries)
        {
            region.Children.Add(Ui.Divider());
            region.Children.Add(WatchRow(entry, compact: false));
        }
    }

    private static Grid RowGrid(bool compact)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new() { Width = new GridLength(compact ? 3 : 2.3, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(compact ? 2 : 1.55, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1.25, GridUnitType.Star) });
        if (!compact) row.ColumnDefinitions.Add(new() { Width = new GridLength(1.12, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(compact ? 70 : 75) });
        return row;
    }

    private UIElement WatchRow(WatchEntry entry, bool compact)
    {
        var config = entry.Config;
        var status = entry.Status;
        var row = RowGrid(compact);
        var title = Ui.Button(config.Name, () => ShowDetail(config.Id), Ui.IconFor(config.Source.Kind), ghost: true);
        title.HorizontalContentAlignment = HorizontalAlignment.Left;
        title.ToolTip = config.Name;
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = Ui.Gap(-6, 0, 8) };
        name.Children.Add(title);
        Ui.Add(name, Ui.Text(SourceCatalog.For(config.Source.Kind) + " · " + RuleNames.Get(config.Rule.Kind) +
            (config.Rule.Operand.Length > 0 ? " " + config.Rule.Operand : ""), 11, Ui.Muted), 11, -2, 0, 5);
        Ui.Cell(row, name, 0);
        var value = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        value.Children.Add(Ui.Text(Ui.State(status.State), 12, Ui.StateColor(status.State), true));
        Ui.Add(value, Ui.Text(SourceSafety.PublicValue(status.Current?.Text ?? status.Error), 11, Ui.Muted), 0, 3, 8);
        Ui.Cell(row, value, 1);
        var times = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        times.Children.Add(Ui.Text(Ui.Time(status.Checked, "HH:mm:ss"), 12, Ui.Muted));
        if (!compact) Ui.Add(times, Ui.Text("Next " + Ui.Time(status.Next, "HH:mm:ss"), 11, Ui.Muted), 0, 3, 6);
        Ui.Cell(row, times, 2);
        if (!compact)
        {
            var channels = Ui.Text(ChannelText(config.Channels), 11, Ui.Muted, wrap: true);
            channels.Margin = Ui.Gap(0, 0, 8);
            Ui.Cell(row, channels, 3);
        }
        var actions = Ui.Horizontal();
        var pause = status.Enabled;
        if (status.State != WatchState.Completed)
            actions.Children.Add(Ui.Button(pause ? "Pause " + config.Name : "Resume " + config.Name,
                () => app.Pause(config.Id, pause), pause ? "pause" : "play", ghost: true, onlyIcon: true));
        actions.Children.Add(Ui.Button("Details for " + config.Name, () => ShowDetail(config.Id), "right", ghost: true, onlyIcon: true));
        Ui.Cell(row, actions, compact ? 3 : 4);
        return new Border { Child = row, Padding = new Thickness(12, 4, 10, 4), MinHeight = 58 };
    }

    private void ShowDetail(Guid id)
    {
        detailId = id;
        section = "All Watches";
        Render();
    }

    private void Detail(Panel page)
    {
        var entry = app.Store.Get(detailId!.Value);
        if (entry is null) { page.Children.Add(Ui.Text("This watch was deleted.")); return; }
        var config = entry.Config;
        var actions = Ui.Horizontal();
        var check = Ui.Button("Check now", () => { }, "activity", primary: true);
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            var ran = await app.Scheduler.CheckNow(config.Id);
            check.IsEnabled = true;
            if (!ran) MessageBox.Show("This watch is already checking or all check slots are busy.", "WATCH");
            app.Refresh();
        };
        Ui.Add(actions, check, 0, 0, 8);
        actions.Children.Add(Ui.Button("Edit", () => app.Edit(config)));
        Heading(page, config.Name, SourceCatalog.For(config.Source.Kind) + " · " + config.Source.Mode, actions);
        var controls = Ui.Horizontal();
        if (entry.Status.State != WatchState.Completed)
            Ui.Add(controls, Ui.Button(entry.Status.Enabled ? "Pause" : "Resume", () =>
            { app.Pause(config.Id, app.Store.Get(config.Id)?.Status.Enabled == true); ShowDetail(config.Id); },
            entry.Status.Enabled ? "pause" : "play"), 0, 0, 8);
        if (app.CanOpen(entry)) Ui.Add(controls, Ui.Button("Open source", () => app.Open(entry), "upRight"), 0, 0, 8);
        controls.Children.Add(Ui.Button("Delete watch", () =>
        {
            if (MessageBox.Show($"Delete “{config.Name}”? Its history remains until cleared.", "Delete watch",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            app.Delete(config.Id);
            Navigate("All Watches");
        }, ghost: true));
        Ui.Add(page, controls, 0, 0, 0, 16);
        var definition = new StackPanel();
        definition.Children.Add(Ui.Text("Configuration", 15, bold: true));
        Ui.Add(definition, Ui.Text(config.Source.Target, 13, Ui.Muted, wrap: true), 0, 8);
        Ui.Add(definition, Ui.Text($"{RuleNames.Get(config.Rule.Kind)} {config.Rule.Operand}  ·  Every {config.IntervalSeconds}s  ·  " +
            (config.Once ? "One-time" : "Continuous") + "  ·  " + ChannelText(config.Channels), 13, Ui.Muted, wrap: true), 0, 5);
        Ui.Add(page, Ui.Surface(definition, 15, Ui.Panel), 0, 0, 0, 14);
        live = new StackPanel();
        page.Children.Add(live);
        DrawDetail(live, config.Id);
    }

    private void DrawDetail(StackPanel region, Guid id)
    {
        region.Children.Clear();
        var entry = app.Store.Get(id);
        if (entry is null) return;
        var status = entry.Status;
        var columns = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var (title, content, color) in new[]
        {
            ("Current value", status.Current?.Text ?? "Awaiting first check", Ui.Ink),
            ("Previous value", status.Previous?.Text ?? "—", Ui.Muted),
            ("State", Ui.State(status.State), Ui.StateColor(status.State))
        })
        {
            var panel = new StackPanel { Margin = Ui.Gap(0, 0, 10) };
            panel.Children.Add(Ui.Text(title, 12, Ui.Muted));
            Ui.Add(panel, Ui.Text(SourceSafety.Clip(content, 350), 14, color, true, true), 0, 5);
            columns.Children.Add(panel);
        }
        var card = new StackPanel();
        card.Children.Add(columns);
        Ui.Add(card, Ui.Text($"Last checked {Ui.Time(status.Checked)}  ·  Next check {Ui.Time(status.Next)}", 12, Ui.Muted, wrap: true), 0, 12);
        if (status.Error is not null) Ui.Add(card, Ui.Text(status.Error, 12, Ui.Failure, wrap: true), 0, 6);
        region.Children.Add(Ui.Surface(card, 15));
        Ui.Add(region, SectionHeader("Monitoring history"), 0, 22, 0, 9);
        var history = new StackPanel();
        HistoryList(history, app.Store.History(id, 80));
        region.Children.Add(Ui.Surface(history));
    }

    private void HistoryPage(Panel page)
    {
        var actions = Ui.Horizontal();
        Ui.Add(actions, Ui.Button("Clear history", () =>
        {
            if (MessageBox.Show("Permanently delete all history?", "Clear history", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            app.Store.ClearHistory();
            UpdateData();
        }, ghost: true), 0, 0, 6);
        actions.Children.Add(Ui.Button("Export CSV", () =>
        {
            ActionWithFeedback(() =>
            {
                var save = new SaveFileDialog { FileName = "watch-history.csv", Filter = "CSV file|*.csv" };
                if (save.ShowDialog(this) == true)
                    WriteHistory(save.FileName, GetHistory(100000));
            });
        }, "upRight"));
        Heading(page, "History", "Review checks, triggers, errors and notification delivery.", actions);
        var filters = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5 };
        var names = new[] { new WatchChoice(null, "All watches") }.Concat(app.Entries.Select(e => new WatchChoice(e.Config.Id, e.Config.Name))).ToArray();
        var watch = Ui.Combo("Watch", names, names.FirstOrDefault(item => item.Id == historyWatch));
        var source = Ui.Combo("Source", new[] { "All sources" }.Concat(Enum.GetNames<SourceKind>()), historySource);
        var kind = Ui.Combo("Event", new[] { "All events", "Check", "Trigger", "Error", "Delivered", "Delivery failed" }, historyKind);
        var channel = Ui.Combo("Destination", new[] { "All destinations" }.Concat(Enum.GetNames<Channel>().Skip(1)), historyChannel);
        var date = new DatePicker { SelectedDate = historyDate, MinHeight = 34 };
        foreach (var (label, view) in new (string, FrameworkElement)[] { ("Watch", watch), ("Source", source), ("Event", kind),
            ("Destination", channel), ("Since", date) })
            Ui.Add(filters, Ui.Field(label, view), 0, 0, 7, 12);
        page.Children.Add(filters);
        live = new StackPanel();
        page.Children.Add(Ui.Surface(live));
        watch.SelectionChanged += (_, _) => { historyWatch = (watch.SelectedItem as WatchChoice)?.Id; DrawHistory(); };
        source.SelectionChanged += (_, _) => { historySource = source.SelectedItem?.ToString() ?? "All sources"; DrawHistory(); };
        kind.SelectionChanged += (_, _) => { historyKind = kind.SelectedItem?.ToString() ?? "All events"; DrawHistory(); };
        channel.SelectionChanged += (_, _) => { historyChannel = channel.SelectedItem?.ToString() ?? "All destinations"; DrawHistory(); };
        date.SelectedDateChanged += (_, _) => { historyDate = date.SelectedDate; DrawHistory(); };
        DrawHistory();
    }

    private sealed record WatchChoice(Guid? Id, string Name) { public override string ToString() => Name; }

    private IReadOnlyList<HistoryItem> GetHistory(int limit) => app.Store.History(historyWatch, limit,
        historyDate is { } date ? new DateTimeOffset(date) : null, historyKind == "All events" ? null : historyKind,
        Enum.TryParse<SourceKind>(historySource, out var source) ? source : null,
        Enum.TryParse<Channel>(historyChannel, out var channel) ? channel : null);

    private void DrawHistory()
    {
        if (live is not null) HistoryList(live, GetHistory(250));
    }

    private void HistoryList(StackPanel panel, IReadOnlyList<HistoryItem> rows)
    {
        panel.Children.Clear();
        if (rows.Count == 0)
            Ui.Add(panel, Ui.Text("No events match this view.", 13, Ui.Muted), 15, 17, 15, 17);
        foreach (var row in rows)
        {
            if (panel.Children.Count > 0) panel.Children.Add(Ui.Divider());
            panel.Children.Add(HistoryRow(row));
        }
    }

    private UIElement HistoryRow(HistoryItem row)
    {
        var alert = row.Kind is "Error" or "Delivery failed";
        var triggered = row.Kind == "Trigger";
        var color = alert ? Ui.Failure : triggered ? Ui.Success : Ui.Muted;
        var grid = new Grid { Margin = Ui.Gap(14, 8, 14, 8), MinHeight = 34 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(120) });
        Ui.Cell(grid, Ui.Icon(alert ? "warning" : triggered ? "check" : "history", 17, color), 0);
        var labels = new StackPanel();
        labels.Children.Add(Ui.Text(row.Name + " · " + row.Kind + (row.Channel != Channel.None ? " · " + row.Channel : ""), 13, Ui.Ink, true));
        var description = row.Summary + (row.Current is null ? "" : " · " + SourceSafety.PublicValue(row.Current));
        var desc = Ui.Text(description, 11, Ui.Muted);
        desc.ToolTip = description;
        Ui.Add(labels, desc, 0, 3, 10);
        Ui.Cell(grid, labels, 1);
        var date = Ui.Text(Ui.Time(row.Time, "dd MMM HH:mm:ss"), 11, Ui.Muted);
        date.TextAlignment = TextAlignment.Right;
        Ui.Cell(grid, date, 2);
        return grid;
    }

    private static void WriteHistory(string path, IReadOnlyList<HistoryItem> rows)
    {
        using var file = new StreamWriter(path, false, new UTF8Encoding(true));
        file.WriteLine("Time,Watch,Source,Event,Destination,Summary,Previous,Current");
        foreach (var row in rows)
            file.WriteLine(string.Join(',', new[] { row.Time.ToString("o"), row.Name, row.Source.ToString(), row.Kind, row.Channel.ToString(),
                row.Summary, row.Previous ?? "", row.Current ?? "" }.Select(value =>
                "\"" + ((value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' || value.StartsWith('\t') || value.StartsWith('\r'))
                    ? "'" + value : value).Replace("\"", "\"\"") + "\"")));
    }

    public void UpdateFooter()
    {
        var enabled = app.Entries.Count(entry => entry.Status.Enabled);
        var visual = app.Entries.Count(entry => entry.Status.Enabled && entry.Config.Source.Kind == SourceKind.Screen);
        footer.Text = enabled == 1 ? "1 watch active" : $"{enabled} watches active";
        running.Text = app.EngineStatus ?? (visual > 0 ? $"{visual} visual {(visual == 1 ? "watch" : "watches")} active" : "On this device");
        running.Foreground = app.EngineStatus is null ? Ui.Muted : Ui.Failure;
    }

    public void UpdateData()
    {
        UpdateFooter();
        if (!IsVisible || live is null || live.IsKeyboardFocusWithin) return;
        if (detailId is { } id) DrawDetail(live, id);
        else switch (section)
        {
            case "Overview": DrawOverview(live); break;
            case "All Watches": DrawWatches(live); break;
            case "History": DrawHistory(); break;
        }
    }

    private static bool IsError(WatchState state) => state is WatchState.Unavailable or WatchState.Error or WatchState.Authentication;
    internal static bool CanOpen(SourceKind source) => source is not (SourceKind.Screen or SourceKind.System or SourceKind.Process);
    internal static string ChannelText(Channel channels) => channels == Channel.None ? "None" :
        string.Join(", ", Enum.GetValues<Channel>().Where(channel => channel != Channel.None && channels.HasFlag(channel))
            .Select(channel => channel == Channel.Ntfy ? "ntfy" : channel.ToString()));

    private void ActionWithFeedback(Action action)
    {
        try { action(); }
        catch (Exception error) { MessageBox.Show(error is ArgumentException ? error.Message : "WATCH could not complete this operation.", "WATCH"); }
    }
}

