using System.Diagnostics;
using System.Globalization;

namespace Watch.Desktop;

internal sealed class WatchEditor : Window
{
    private readonly WatchApp app;
    private readonly WatchConfig? original;
    private readonly bool isDraft;
    private readonly Guid id;
    private readonly CancellationTokenSource requests = new();
    private readonly TextBox name;
    private readonly ComboBox category;
    private readonly ComboBox mode;
    private readonly TextBox target;
    private readonly TextBox argument;
    private readonly TextBox extra;
    private readonly PasswordBox secret;
    private readonly CheckBox clearSecret;
    private readonly ComboBox rule;
    private readonly TextBox operand;
    private readonly TextBox interval;
    private readonly TextBox cooldown;
    private readonly TextBox retries;
    private readonly TextBox samples;
    private readonly TextBox duration;
    private readonly TextBox hysteresis;
    private readonly ComboBox priority;
    private readonly CheckBox once;
    private readonly Dictionary<Channel, CheckBox> channels = new();
    private readonly StackPanel sourceContent = new();
    private readonly StackPanel conditionContent = new();
    private readonly TextBlock feedback;
    private readonly Button save;
    private readonly Button test;
    private string regionSignature = "";
    private bool constructing = true;
    private bool busy;
    private bool closed;
    public bool Saved { get; private set; }
    private Ui Ui => app.Palette;

    private sealed record RuleChoice(RuleKind Kind)
    {
        public override string ToString() => RuleNames.Get(Kind);
    }

    private sealed record WatchTemplate(string Label, SourceKind Kind, string Mode, RuleKind Rule, string Operand = "",
        string Argument = "", string Extra = "", string Target = "")
    {
        public override string ToString() => Label;
    }

    private static readonly WatchTemplate[] Templates =
    [
        new("Choose a template", SourceKind.Website, "Text", RuleKind.Changed),
        new("Website text changed", SourceKind.Website, "Text", RuleKind.Changed),
        new("Product price dropped below a number", SourceKind.Website, "Price", RuleKind.Less, "5000"),
        new("GitHub workflow succeeded", SourceKind.GitHub, "Successful run", RuleKind.Completed),
        new("New PDF in a folder", SourceKind.Folder, "Newest file", RuleKind.Changed, Argument: "*.pdf", Extra: "stable"),
        new("Download completed", SourceKind.File, "Download complete", RuleKind.Completed),
        new("CPU usage above 90%", SourceKind.System, "CPU usage", RuleKind.Greater, "90", Target: "This PC"),
        new("Local server unavailable", SourceKind.Api, "Status", RuleKind.AtLeast, "500", Target: "http://localhost:3000/"),
        new("Local TCP listener stopped", SourceKind.Process, "Local TCP port", RuleKind.Disappeared, Target: "3000"),
        new("Log error appeared", SourceKind.Log, "Error", RuleKind.Changed),
        new("Training completed", SourceKind.Training, "Progress", RuleKind.Completed),
        new("On-screen text changed", SourceKind.Screen, "OCR text", RuleKind.Changed)
    ];

    public WatchEditor(WatchApp app, WatchConfig? config, SourceKind? source, bool draft)
    {
        this.app = app;
        original = config;
        isDraft = draft;
        id = config?.Id ?? Guid.NewGuid();
        Title = config is null || draft ? "Create watch" : "Edit watch";
        Width = 670;
        Height = 760;
        MinWidth = 510;
        MinHeight = 530;
        MaxHeight = Math.Max(560, SystemParameters.WorkArea.Height - 28);
        WindowStartupLocation = app.IsolatedProfile ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Background = Ui.Canvas;
        FontFamily = Ui.Font;
        ShowInTaskbar = app.IsolatedProfile;
        UseLayoutRounding = true;
        SourceInitialized += (_, _) => Native.TitleTheme(new System.Windows.Interop.WindowInteropHelper(this).Handle, Ui.Dark);

        var initial = config?.Source.Kind ?? source ?? SourceKind.Website;
        var catalog = SourceCatalog.For(initial);
        name = Ui.Input("Watch name", config?.Name ?? "");
        name.MaxLength = 100;
        category = Ui.Combo("Source type", SourceCatalog.All, catalog);
        mode = Ui.Combo("Source mode", EditableModes(catalog), config?.Source.Mode);
        target = Ui.Input("Source target", config?.Source.Target ?? "");
        target.MaxLength = 2048;
        argument = Ui.Input("Source filter", config?.Source.Argument ?? "");
        extra = Ui.Input("Source options", config?.Source.Extra ?? "");
        secret = Ui.Password("API header value");
        clearSecret = Ui.Check("Remove the saved API header value", false);
        if (initial == SourceKind.Screen) regionSignature = config?.Source.Extra ?? "";
        var kinds = Enum.GetValues<RuleKind>().Select(kind => new RuleChoice(kind)).ToArray();
        rule = Ui.Combo("Condition", kinds, kinds.Single(choice => choice.Kind == (config?.Rule.Kind ?? RuleKind.Changed)));
        operand = Ui.Input("Condition value", config?.Rule.Operand ?? "");
        interval = Ui.Input("Check interval", (config?.IntervalSeconds ?? Math.Max(catalog.Minimum, app.Preferences.DefaultInterval)).ToString(CultureInfo.InvariantCulture));
        cooldown = Ui.Input("Cooldown seconds", (config?.CooldownSeconds ?? 0).ToString(CultureInfo.InvariantCulture));
        retries = Ui.Input("Retry count", (config?.Retries ?? 3).ToString(CultureInfo.InvariantCulture));
        samples = Ui.Input("Matching sample count", (config?.Rule.Samples ?? 1).ToString(CultureInfo.InvariantCulture));
        duration = Ui.Input("Minimum duration in seconds", (config?.Rule.DurationSeconds ?? 0).ToString(CultureInfo.InvariantCulture));
        hysteresis = Ui.Input("Threshold hysteresis", (config?.Rule.Hysteresis ?? 0).ToString(CultureInfo.InvariantCulture));
        priority = Ui.Combo("Notification priority", Enum.GetValues<Priority>(), config?.Priority ?? Priority.Normal);
        once = Ui.Check("Stop after the first trigger", config?.Once == true);
        feedback = Ui.Text("", 12, Ui.Muted, wrap: true);
        var dock = new DockPanel { LastChildFill = true };
        var footer = new Grid { Margin = Ui.Gap(24, 13, 24, 13) };
        footer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        feedback.MaxHeight = 64;
        Ui.Cell(footer, feedback, 0);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = Ui.Gap(0, 7) };
        Ui.Add(buttons, Ui.Button("Cancel", Close, ghost: true), 0, 0, 7);
        test = Ui.Button("Test watch", () => { }, "activity");
        test.Click += async (_, _) => await Test();
        Ui.Add(buttons, test, 0, 0, 7);
        save = Ui.Button(config is null || draft ? "Create watch" : "Save changes", Save, "check", primary: true);
        buttons.Children.Add(save);
        Ui.Cell(footer, buttons, 0, 1);
        var bar = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Ui.Line, Background = Ui.Rail };
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);

        var content = new StackPanel { Margin = Ui.Gap(25, 21, 25, 24) };
        content.Children.Add(Ui.Text(Title, 29, bold: true));
        Ui.Add(content, Ui.Text(draft ? "Review the suggested source and condition before enabling this watch."
            : "Choose what to monitor and when WATCH should tell you.", 13, Ui.Muted, wrap: true), 0, 5, 0, 15);
        if (config is null)
        {
            var template = Ui.Combo("Watch template", Templates);
            var form = Ui.Horizontal();
            var draftButton = Ui.Button("Draft from instructions", () => Draft(), ghost: true);
            template.MinWidth = 250;
            Ui.Add(form, template, 0, 0, 10);
            form.Children.Add(draftButton);
            Ui.Add(content, form, 0, 0, 0, 13);
            template.SelectionChanged += (_, _) =>
            {
                if (template.SelectedIndex <= 0 || template.SelectedItem is not WatchTemplate item) return;
                ApplyTemplate(item);
            };
        }
        content.Children.Add(Ui.Field("Watch name", name));
        Pair(content, "Source", category, "Read", mode);
        content.Children.Add(sourceContent);
        content.Children.Add(Ui.Divider(1, 13));
        Pair(content, "Notify when", rule, "Check every (seconds)", interval);
        content.Children.Add(conditionContent);

        var destinations = new WrapPanel();
        foreach (var channel in Enum.GetValues<Channel>().Where(channel => channel != Channel.None))
        {
            var field = Ui.Check(channel == Channel.Ntfy ? "ntfy" : channel.ToString(),
                (config?.Channels ?? (Channel.Island | Channel.Windows)).HasFlag(channel));
            channels.Add(channel, field);
            destinations.Children.Add(field);
        }
        content.Children.Add(Ui.Field("Notification destinations", destinations));
        content.Children.Add(once);
        var advancedBody = new StackPanel { Margin = Ui.Gap(0, 9) };
        Pair(advancedBody, "Priority", priority, "Cooldown (seconds)", cooldown);
        Pair(advancedBody, "Retries", retries, "Matching samples", samples);
        Pair(advancedBody, "Minimum duration (seconds)", duration, "Threshold hysteresis", hysteresis);
        var advanced = new Expander { Header = "Advanced settings", Foreground = Ui.Ink, Content = advancedBody, Margin = Ui.Gap(0, 8) };
        content.Children.Add(advanced);
        dock.Children.Add(Ui.Scroll(content));
        Content = dock;

        category.SelectionChanged += (_, _) =>
        {
            var definition = Definition;
            mode.ItemsSource = EditableModes(definition);
            mode.SelectedIndex = 0;
            if (!constructing)
            {
                target.Text = definition.Kind == SourceKind.System ? "This PC" : "";
                argument.Clear();
                extra.Clear();
                secret.Clear();
                clearSecret.IsChecked = false;
                regionSignature = "";
                if (int.TryParse(interval.Text, out var seconds) && seconds < definition.Minimum)
                    interval.Text = definition.Minimum.ToString(CultureInfo.InvariantCulture);
            }
            DrawSource();
        };
        mode.SelectionChanged += (_, _) => DrawSource();
        rule.SelectionChanged += (_, _) => DrawCondition();
        DrawSource();
        DrawCondition();
        constructing = false;
        Closed += (_, _) => { closed = true; requests.Cancel(); };
    }

    private SourceDefinition Definition => (SourceDefinition)category.SelectedItem;
    private RuleKind RuleKindValue => (rule.SelectedItem as RuleChoice)?.Kind ?? RuleKind.Changed;

    private void DrawSource()
    {
        Detach(target); Detach(argument); Detach(extra); Detach(secret); Detach(clearSecret);
        sourceContent.Children.Clear();
        var definition = Definition;
        var modeName = mode.SelectedItem?.ToString() ?? definition.Modes[0];
        if (definition.Kind == SourceKind.Screen)
        {
            target.IsReadOnly = true;
            if (modeName == QuickRequest.SourceMode)
            {
                sourceContent.Children.Add(Ui.Field("Saved selection", target,
                    "Use Select to watch on the island to choose a different area."));
                return;
            }
            var pick = Ui.Button("Select region", () =>
            {
                if (app.PickRegion(this) is not { } selection) return;
                target.Text = selection.Region.ToString();
                regionSignature = selection.Signature;
                feedback.Text = "Region selected. Use Test watch to preview the result.";
            }, "display");
            var fields = new DockPanel();
            DockPanel.SetDock(pick, Dock.Right);
            Ui.Add(fields, pick, 8);
            fields.Children.Add(target);
            sourceContent.Children.Add(Ui.Field("Screen region", fields, "Fixed screen coordinates. Keep the monitored content visible."));
            return;
        }
        target.IsReadOnly = false;
        var field = definition.Kind switch
        {
            SourceKind.System => modeName == "Disk free GB" ? "Drive (for example C:\\)" : modeName.StartsWith("GPU") ? "NVIDIA GPU index" : "Target",
            SourceKind.Process => modeName == "Local TCP port" ? "Local TCP port" : "Executable name",
            _ => definition.TargetLabel
        };
        var picker = definition.Kind switch
        {
            SourceKind.File or SourceKind.Log or SourceKind.Training => Ui.Button("Browse", () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { CheckFileExists = true };
                if (dialog.ShowDialog(this) == true) target.Text = dialog.FileName;
            }, "folder"),
            SourceKind.Folder => Ui.Button("Browse", () =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog();
                if (dialog.ShowDialog(this) == true) target.Text = dialog.FolderName;
            }, "folder"),
            SourceKind.Process when modeName != "Local TCP port" => Ui.Button("Choose process", ChooseProcess, "search"),
            _ => null
        };
        FrameworkElement input = target;
        if (picker is not null)
        {
            var combined = new DockPanel();
            DockPanel.SetDock(picker, Dock.Right);
            Ui.Add(combined, picker, 8);
            combined.Children.Add(target);
            input = combined;
        }
        sourceContent.Children.Add(Ui.Field(field, input));
        if (definition.ArgumentLabel.Length > 0 &&
            !(definition.Kind == SourceKind.Website && modeName is "Status" or "Response time") &&
            !(definition.Kind == SourceKind.Api && modeName != "JSON value") &&
            !(definition.Kind == SourceKind.Training && modeName == "Progress"))
            sourceContent.Children.Add(Ui.Field(definition.ArgumentLabel, argument));
        if (definition.ExtraLabel.Length > 0)
            sourceContent.Children.Add(Ui.Field(definition.ExtraLabel, extra));
        if (definition.Kind == SourceKind.Api)
        {
            sourceContent.Children.Add(Ui.Field("Secret header value", secret, "Leave blank to keep an existing value."));
            if (original is not null && !isDraft) sourceContent.Children.Add(clearSecret);
        }
    }

    private void DrawCondition()
    {
        Detach(operand);
        conditionContent.Children.Clear();
        if (Conditions.IsNumeric(RuleKindValue) || RuleKindValue is RuleKind.Equals or RuleKind.NotEquals or RuleKind.Contains or RuleKind.NotContains or RuleKind.Regex)
            conditionContent.Children.Add(Ui.Field(Conditions.IsNumeric(RuleKindValue) ? "Threshold or percentage" : "Compare against", operand));
    }

    private IEnumerable<string> EditableModes(SourceDefinition definition) => definition.Modes.Where(value =>
        value != QuickRequest.SourceMode || original?.Source.Mode == QuickRequest.SourceMode);

    private static void Detach(FrameworkElement element)
    {
        if (element.Parent is Panel panel) panel.Children.Remove(element);
    }

    private void Pair(Panel panel, string label, FrameworkElement field, string label2, FrameworkElement field2)
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        Ui.Add(grid, Ui.Field(label, field), 0, 0, 7, 12);
        Ui.Add(grid, Ui.Field(label2, field2), 7, 0, 0, 12);
        panel.Children.Add(grid);
    }

    private void ApplyTemplate(WatchTemplate template)
    {
        category.SelectedItem = SourceCatalog.For(template.Kind);
        mode.SelectedItem = template.Mode;
        rule.SelectedItem = new RuleChoice(template.Rule);
        target.Text = template.Target;
        argument.Text = template.Argument;
        extra.Text = template.Extra;
        operand.Text = template.Operand;
        if (name.Text.Length == 0) name.Text = template.Label;
    }

    private void ChooseProcess()
    {
        var candidates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
                try { candidates.Add(process.ProcessName); }
                catch (InvalidOperationException) { }
        }
        var window = new Window { Owner = this, Title = "Choose a process", Width = 400, Height = 470,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Ui.Canvas, ShowInTaskbar = false };
        var items = new ListBox { ItemsSource = candidates, Background = Ui.Canvas, Foreground = Ui.Ink, FontFamily = Ui.Font };
        var search = Ui.Input("Search running processes");
        search.TextChanged += (_, _) => items.ItemsSource = candidates.Where(item => item.Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(search, Dock.Top);
        Ui.Add(root, search, 0, 0, 0, 12);
        var select = Ui.Button("Use selected process", () =>
        {
            if (items.SelectedItem is not string value) return;
            target.Text = value;
            window.DialogResult = true;
        }, primary: true);
        DockPanel.SetDock(select, Dock.Bottom);
        Ui.Add(root, select, 0, 12);
        root.Children.Add(items);
        window.Content = root;
        window.ShowDialog();
    }

    private void Draft()
    {
        var settings = app.Store.Settings("ai", new AiSettings());
        if (!settings.Enabled)
        {
            feedback.Text = "Enable a provider in Integrations to draft a watch from instructions.";
            feedback.Foreground = Ui.Failure;
            return;
        }
        var window = new Window { Owner = this, Title = "Draft from instructions", Width = 500, Height = 340,
            ShowInTaskbar = false, Background = Ui.Canvas, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var form = new StackPanel { Margin = new Thickness(20) };
        var instruction = Ui.Input("Watch instructions");
        instruction.MaxLength = 2000;
        instruction.MinHeight = 90;
        instruction.TextWrapping = TextWrapping.Wrap;
        instruction.AcceptsReturn = true;
        form.Children.Add(Ui.Field("What should WATCH look for?", instruction,
            "Your instructions are sent to the provider you selected in Integrations."));
        var status = Ui.Text("", 12, Ui.Muted, wrap: true);
        form.Children.Add(status);
        var draftButton = Ui.Button("Send instructions and draft", () => { }, primary: true);
        using var cancel = new CancellationTokenSource();
        window.Closed += (_, _) => cancel.Cancel();
        draftButton.Click += async (_, _) =>
        {
            draftButton.IsEnabled = false;
            status.Text = "Requesting a draft…";
            try
            {
                var draft = await app.Ai.Draft(instruction.Text, settings, cancel.Token);
                if (cancel.IsCancellationRequested) return;
                category.SelectedItem = SourceCatalog.For(draft.Source.Kind);
                mode.SelectedItem = draft.Source.Mode;
                rule.SelectedItem = new RuleChoice(draft.Rule.Kind);
                name.Text = draft.Name;
                target.Text = draft.Source.Target;
                argument.Text = draft.Source.Argument;
                operand.Text = draft.Rule.Operand;
                feedback.Text = "Review the draft and test the source before saving.";
                feedback.Foreground = Ui.Muted;
                window.DialogResult = true;
            }
            catch (Exception error)
            {
                if (!cancel.IsCancellationRequested) status.Text = Scheduler.SafeFailure(error).Message;
            }
            finally { draftButton.IsEnabled = true; }
        };
        Ui.Add(form, draftButton, 0, 10);
        window.Content = form;
        window.ShowDialog();
    }

    private WatchConfig ReadConfig()
    {
        var definition = Definition;
        if (!Observation.TryNumber(hysteresis.Text, out var margin))
            throw new ArgumentException("Enter a valid hysteresis value.");
        var destinations = channels.Where(pair => pair.Value.IsChecked == true).Aggregate(Channel.None, (mask, pair) => mask | pair.Key);
        if (name.Text.Trim().Length == 0) throw new ArgumentException("Enter a watch name.");
        if (target.Text.Trim().Length == 0) throw new ArgumentException("Enter or select a source.");
        var chosenRule = RuleKindValue;
        var compare = Conditions.IsNumeric(chosenRule) || chosenRule is RuleKind.Equals or RuleKind.NotEquals or RuleKind.Contains
            or RuleKind.NotContains or RuleKind.Regex;
        if (compare && operand.Text.Trim().Length == 0) throw new ArgumentException("Enter a condition value.");
        return new WatchConfig(id, name.Text.Trim(), new(definition.Kind, target.Text.Trim(),
            mode.SelectedItem?.ToString() ?? definition.Modes[0], argument.Text.Trim(),
            definition.Kind == SourceKind.Screen ? regionSignature : extra.Text.Trim()),
            new(chosenRule, compare ? operand.Text.Trim() : "", margin, Parse(samples, 1, 20), Parse(duration, 0, 86400)),
            Parse(interval, definition.Minimum, 86400), once.IsChecked == true, destinations,
            (Priority)(priority.SelectedItem ?? Priority.Normal), Parse(cooldown, 0, 86400), Parse(retries, 0, 10),
            original?.Created ?? DateTimeOffset.UtcNow).Validate();
    }

    private static int Parse(TextBox field, int from, int to) =>
        int.TryParse(field.Text, CultureInfo.InvariantCulture, out var value) && value >= from && value <= to
        ? value : throw new ArgumentException($"{System.Windows.Automation.AutomationProperties.GetName(field)} must be between {from} and {to}.");

    private async Task Test()
    {
        if (busy) return;
        busy = true;
        test.IsEnabled = save.IsEnabled = false;
        feedback.Text = "Checking source…";
        feedback.Foreground = Ui.Muted;
        try
        {
            var config = ReadConfig();
            var replacement = clearSecret.IsChecked == true ? "" : secret.Password.Length == 0 ? null : secret.Password;
            if (replacement is null && config.Source.Kind == SourceKind.Api && config.Source.Extra.Length > 0 &&
                original?.Source is { Kind: SourceKind.Api } old && OriginChanged(old, config.Source))
                throw new ArgumentException("Re-enter the API header value when changing the endpoint's origin.");
            var value = await app.Preview(config, this, requests.Token, replacement);
            if (closed) return;
            var match = Conditions.Evaluate(config.Rule, null, value);
            feedback.Text = "Detected: " + SourceSafety.PublicValue(value.Text) + "   ·   " +
                (Conditions.IsPulse(config.Rule.Kind) ? "The next observation can be compared with this baseline."
                    : match ? "Condition currently matches." : "Condition currently does not match.");
            feedback.Foreground = Ui.Success;
        }
        catch (Exception error)
        {
            if (!closed) ShowError(error);
        }
        finally
        {
            busy = false;
            if (!closed) test.IsEnabled = save.IsEnabled = true;
        }
    }

    private void Save()
    {
        try
        {
            var config = ReadConfig();
            var key = "watch-" + id;
            var previous = app.Secrets.Read(key);
            var replacement = config.Source.Kind == SourceKind.Api && config.Source.Extra.Length > 0 && clearSecret.IsChecked != true
                ? secret.Password.Length > 0 ? secret.Password : previous : null;
            if (config.Source.Kind == SourceKind.Api && config.Source.Extra.Length > 0 && replacement is null)
                throw new ArgumentException("Enter the API header value or remove the header name.");
            if (config.Source.Kind == SourceKind.Api && original?.Source is { Kind: SourceKind.Api } old &&
                secret.Password.Length == 0 && replacement is not null &&
                OriginChanged(old, config.Source))
                throw new ArgumentException("Re-enter the API header value when changing the endpoint's origin.");
            if (replacement != previous)
            {
                if (replacement is null) app.Secrets.Delete(key);
                else app.Secrets.Write(key, replacement);
            }
            try { app.Store.Save(config); }
            catch
            {
                if (replacement != previous)
                {
                    if (previous is null) app.Secrets.Delete(key);
                    else app.Secrets.Write(key, previous);
                }
                throw;
            }
            app.Scheduler.Cancel(id);
            Saved = true;
            DialogResult = true;
        }
        catch (Exception error) { ShowError(error); }
    }

    private void ShowError(Exception error)
    {
        feedback.Text = error is ArgumentException or SourceException ? error.Message : Scheduler.SafeFailure(error).Message;
        feedback.Foreground = Ui.Failure;
    }

    private static bool OriginChanged(Source old, Source updated) =>
        SourceSafety.HttpUri(old.Target).GetLeftPart(UriPartial.Authority) != SourceSafety.HttpUri(updated.Target).GetLeftPart(UriPartial.Authority);
}

