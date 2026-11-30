using System.Globalization;
using System.Text.RegularExpressions;

namespace Watch.Core;

public enum SourceKind { Website, File, Folder, GitHub, System, Process, Api, Log, Training, Screen, BrowserTab }
public enum RuleKind { Changed, Increased, Decreased, Equals, NotEquals, Greater, AtLeast, Less, AtMost, Contains, NotContains, Regex, Appeared, Disappeared, Completed, Failed, Crossed, PercentChanged }
[Flags]
public enum Channel { None = 0, Island = 1, Windows = 2, Sound = 4, Ntfy = 8, Telegram = 16 }
public enum WatchState { Active, Paused, Satisfied, Unavailable, Authentication, Completed, Error, Stopped }
public enum Priority { Normal, High, Critical }

public sealed record Source(SourceKind Kind, string Target, string Mode, string Argument = "", string Extra = "");
public sealed record Rule(RuleKind Kind, string Operand = "", double Hysteresis = 0, int Samples = 1, int DurationSeconds = 0);
public sealed record WatchConfig(
    Guid Id, string Name, Source Source, Rule Rule, int IntervalSeconds = 30, bool Once = false,
    Channel Channels = Channel.Island | Channel.Windows, Priority Priority = Priority.Normal,
    int CooldownSeconds = 0, int Retries = 3, DateTimeOffset Created = default)
{
    public WatchConfig Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 100 ||
            string.IsNullOrWhiteSpace(Source.Target) || Source.Target.Length > 2048 ||
            Source.Argument.Length > 4096 || Source.Extra.Length > 4096 || Rule.Operand.Length > 4096 ||
            !Enum.IsDefined(Source.Kind) || !Enum.IsDefined(Rule.Kind) || !Enum.IsDefined(Priority) ||
            (Channels & ~(Channel.Island | Channel.Windows | Channel.Sound | Channel.Ntfy | Channel.Telegram)) != 0)
            throw new ArgumentException("Enter a name and a supported source.");
        if (!SourceCatalog.For(Source.Kind).Modes.Contains(Source.Mode))
            throw new ArgumentException("Select a supported source mode.");
        if (IntervalSeconds < SourceCatalog.For(Source.Kind).Minimum || IntervalSeconds > 86400 ||
            CooldownSeconds is < 0 or > 86400 || Retries is < 0 or > 10 ||
            Rule.Samples is < 1 or > 20 || Rule.DurationSeconds is < 0 or > 86400 ||
            !double.IsFinite(Rule.Hysteresis) || Rule.Hysteresis < 0)
            throw new ArgumentException("Check the interval, cooldown, retry or stability settings.");
        if (Conditions.IsNumeric(Rule.Kind) && !Observation.TryNumber(Rule.Operand, out _))
            throw new ArgumentException("Enter a numeric threshold or percentage.");
        if (Rule.Kind == RuleKind.Regex) _ = Conditions.Pattern(Rule.Operand);
        if (Source.Kind is SourceKind.Website or SourceKind.Api or SourceKind.BrowserTab)
        {
            var uri = SourceSafety.HttpUri(Source.Target);
            if (Source.Kind == SourceKind.Api && Source.Extra.Length > 0 &&
                uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
                throw new ArgumentException("API headers require HTTPS except on loopback.");
        }
        if (Source.Kind == SourceKind.GitHub && !Conditions.Pattern(@"^[a-zA-Z0-9_.-]+/[a-zA-Z0-9_.-]+\z").IsMatch(Source.Target))
            throw new ArgumentException("Enter a GitHub repository as owner/repository.");
        if (Source.Kind == SourceKind.Screen) _ = CaptureRegion.Parse(Source.Target, Source.Mode == QuickRequest.SourceMode);
        return this;
    }
}

public sealed record SourceDefinition(SourceKind Kind, string TargetLabel, string ArgumentLabel, string ExtraLabel,
    int Minimum, params string[] Modes)
{
    public override string ToString() => Kind switch
    {
        SourceKind.Api => "API endpoint", SourceKind.GitHub => "GitHub", SourceKind.Screen => "Screen region",
        SourceKind.Training => "Training metrics", SourceKind.Log => "Log file", SourceKind.BrowserTab => "Browser tab", _ => Kind.ToString()
    };
}

public static class SourceCatalog
{
    public static IReadOnlyList<SourceDefinition> All { get; } =
    [
        new(SourceKind.Website, "Page URL", "CSS selector (optional)", "", 5, "Text", "Price", "Status", "Response time"),
        new(SourceKind.File, "File path", "", "", 2, "Metadata", "Exists", "Size", "Text", "Download complete"),
        new(SourceKind.Folder, "Folder path", "Filename glob (optional)", "Options (recursive, stable)", 2, "Newest file", "File count", "File names"),
        new(SourceKind.GitHub, "Repository (owner/name)", "Workflow filename or ID (optional)", "Branch (optional)", 30, "Workflow result", "Successful run", "Failed run", "Cancelled run", "Latest release", "Latest commit"),
        new(SourceKind.System, "Target (C:\\ for disk, GPU index for NVIDIA, or this PC)", "", "", 3, "CPU usage", "RAM usage", "Disk free GB", "Battery", "Plugged in", "Network connected", "GPU usage", "GPU temperature", "GPU memory MB"),
        new(SourceKind.Process, "Executable name or port number", "", "", 2, "Running", "Memory MB", "Local TCP port"),
        new(SourceKind.Api, "Endpoint URL", "JSON path (optional)", "Secret header name (value stored separately)", 5, "Health", "Status", "Response time", "JSON value"),
        new(SourceKind.Log, "Log file path", "Regex (optional, first group used for number)", "", 2, "Last line", "Matches", "Number", "Error", "Completion"),
        new(SourceKind.Training, "Metric file path", "Field or metric name", "", 2, "JSON", "JSONL", "CSV", "Progress"),
        new(SourceKind.Screen, "Capture region", "", "", 3, "Visual change", "OCR text", "OCR number", QuickRequest.SourceMode),
        new(SourceKind.BrowserTab, "Browser tab", "", "", 4, "Page text")
    ];

    public static SourceDefinition For(SourceKind kind) => All.Single(definition => definition.Kind == kind);
}

public readonly record struct CaptureRegion(int X, int Y, int Width, int Height)
{
    public static CaptureRegion Parse(string text, bool allowLarge = false)
    {
        var parts = text.Split(',');
        var coordinates = parts.Select(p => int.TryParse(p, CultureInfo.InvariantCulture, out var i) ? i : int.MinValue).ToArray();
        if (coordinates.Length != 4 || coordinates.Any(i => i == int.MinValue) ||
            coordinates[2] < 8 || coordinates[2] > (allowLarge ? 10000 : 2560) ||
            coordinates[3] < 8 || coordinates[3] > (allowLarge ? 8500 : 1600) ||
            Math.Abs((long)coordinates[0]) > 100000 || Math.Abs((long)coordinates[1]) > 100000)
            throw new ArgumentException(allowLarge ? "Select an area at least 8 × 8 pixels." :
                "Select a region between 8 × 8 and 2560 × 1600 pixels.");
        return new(coordinates[0], coordinates[1], coordinates[2], coordinates[3]);
    }

    public override string ToString() => FormattableString.Invariant($"{X},{Y},{Width},{Height}");
}

public sealed record Observation(string Text, double? Number = null, bool? Present = null, string? Identity = null,
    string? Link = null, string? Detail = null, long? Cursor = null, string? EventTitle = null, string? EventSummary = null,
    EventTone Tone = EventTone.Neutral)
{
    public static Observation Numeric(double value, string unit = "") =>
        new(value.ToString("0.##", CultureInfo.InvariantCulture) + unit, value);
    public static Observation Presence(bool value, string yes, string no) => new(value ? yes : no, Present: value);
    public static bool TryNumber(string input, out double value) =>
        double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
}

public sealed record WatchStatus(
    WatchState State = WatchState.Active, Observation? Current = null, Observation? Previous = null,
    DateTimeOffset? Checked = null, DateTimeOffset? Next = null, DateTimeOffset? Triggered = null,
    string? Error = null, int Failures = 0, bool Latched = false, int Matches = 0, bool Pending = false,
    string? LastIdentity = null, DateTimeOffset? MatchedSince = null, long Version = 0, int StableChecks = 0)
{
    public bool Enabled => State is not (WatchState.Paused or WatchState.Completed or WatchState.Stopped);
}

public sealed record WatchEntry(WatchConfig Config, WatchStatus Status);
public sealed record WatchEvent(Guid Id, Guid WatchId, string Name, SourceKind Source, string Kind,
    DateTimeOffset Time, string Summary, string? Previous, string? Current, string? Link, Priority Priority,
    string? Title = null, EventTone Tone = EventTone.Neutral);
public sealed record HistoryItem(long Id, Guid WatchId, string Name, SourceKind Source, string Kind, DateTimeOffset Time,
    string Summary, string? Previous, string? Current, Channel Channel = Channel.None, Guid? EventId = null,
    string? Title = null, EventTone Tone = EventTone.Neutral, string? Link = null, Channel Destinations = Channel.None);
public sealed record NotificationRecord(HistoryItem Event, IReadOnlyList<HistoryItem> Deliveries, Channel Pending = Channel.None);
public sealed record Delivery(Guid EventId, Channel Channel, WatchEvent Event, int Attempts, DateTimeOffset Next);
public sealed record CheckContext(WatchConfig Config, Observation? Previous, string? PreviewSecret = null);
public interface ISourceAdapter
{
    IReadOnlyCollection<SourceKind> Kinds { get; }
    Task<Observation> Check(CheckContext context, CancellationToken token);
}
public interface ISecretStore
{
    string? Read(string key);
    void Write(string key, string value);
    void Delete(string key);
}
public sealed class SourceException(string message, bool authentication = false, TimeSpan? retryAfter = null, bool unavailable = true)
    : Exception(message)
{
    public bool Authentication { get; } = authentication;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool Unavailable { get; } = unavailable;
}

public static class SourceSafety
{
    public static Uri HttpUri(string value, bool requireTls = false)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 ||
            (requireTls && uri.Scheme != "https" && !uri.IsLoopback))
            throw new ArgumentException("Enter a valid HTTP or HTTPS URL without embedded credentials.");
        return uri;
    }

    public static string Clip(string text, int length = 2048) =>
        text.Length <= length ? text : text[..length];

    public static string PublicHttpLink(Uri uri) =>
        new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.AbsoluteUri;

    public static string PublicValue(string? value) =>
        value is null ? "" : Clip(value.Replace('\r', ' ').Replace('\n', ' '), 120);
}

