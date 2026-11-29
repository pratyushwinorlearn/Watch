using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Watch.Core;

public sealed class FileSources : ISourceAdapter
{
    private const int MaxRead = 512 * 1024;
    public IReadOnlyCollection<SourceKind> Kinds { get; } = [SourceKind.File, SourceKind.Folder, SourceKind.Log, SourceKind.Training];

    public Task<Observation> Check(CheckContext context, CancellationToken token) => context.Config.Source.Kind switch
    {
        SourceKind.File => ReadFile(context.Config.Source, token),
        SourceKind.Folder => Task.FromResult(ReadFolder(context.Config.Source, token)),
        SourceKind.Log => ReadLog(context, token),
        SourceKind.Training => ReadTraining(context.Config.Source, token),
        _ => throw new InvalidOperationException()
    };

    private static FileInfo? Inspect(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.Directory)) throw new SourceException("Select a file.", unavailable: false);
            return new FileInfo(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static async Task<Observation> ReadFile(Source source, CancellationToken token)
    {
        var file = Inspect(source.Target);
        if (file is null) return Observation.Presence(false, "", "File missing");
        if (source.Mode == "Download complete")
        {
            if (!Stable(file) || new[] { ".part", ".crdownload", ".tmp", ".download" }.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)
                || File.Exists(file.FullName + ".crdownload") || File.Exists(file.FullName + ".part"))
                return Observation.Presence(false, "", "Writing");
            return new("Download complete", Present: true, Identity: FileIdentity(file), Link: file.FullName);
        }
        if (source.Mode == "Exists") return Observation.Presence(true, "File exists", "") with { Link = file.FullName };
        if (source.Mode == "Size") return Observation.Numeric(file.Length, " bytes") with { Present = true, Link = file.FullName };
        if (source.Mode == "Text")
        {
            var (text, _) = await Tail(file, 0, token);
            return TextValue(text, file.FullName);
        }
        return new($"{file.Length:N0} bytes · {file.LastWriteTime.ToLocalTime():g}", Present: true,
            Identity: FileIdentity(file), Link: file.FullName);
    }

    private static Observation ReadFolder(Source source, CancellationToken token)
    {
        var root = Path.GetFullPath(source.Target);
        var options = source.Extra.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = options.Contains("recursive", StringComparer.OrdinalIgnoreCase),
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MaxRecursionDepth = 32
        };
        var files = new List<FileInfo>();
        foreach (var path in Directory.EnumerateFiles(root, "*", enumeration))
        {
            token.ThrowIfCancellationRequested();
            if (!FileSystemName.MatchesSimpleExpression(source.Argument.Length == 0 ? "*" : source.Argument, Path.GetFileName(path), true))
                continue;
            var file = Inspect(path);
            if (file is null || (options.Contains("stable", StringComparer.OrdinalIgnoreCase) && !Stable(file)))
                continue;
            files.Add(file);
            if (files.Count > 10000) throw new SourceException("The folder contains too many matching files. Narrow the filename filter.");
        }
        if (source.Mode == "File count") return Observation.Numeric(files.Count, " files") with { Link = root };
        if (source.Mode == "File names")
        {
            var names = string.Join('\n', files.Select(file => Path.GetRelativePath(root, file.FullName)).Order(StringComparer.OrdinalIgnoreCase));
            return TextValue(names, root) with { Present = files.Count > 0 };
        }
        var newest = files.OrderByDescending(file => file.CreationTimeUtc).ThenByDescending(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.FullName, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        return newest is null ? new("No matching files", Present: false, Link: root)
            : new(Path.GetRelativePath(root, newest.FullName), Present: true,
                Identity: newest.FullName + "|" + newest.CreationTimeUtc.Ticks, Link: newest.FullName);
    }

    private static async Task<Observation> ReadLog(CheckContext context, CancellationToken token)
    {
        var source = context.Config.Source;
        var file = Inspect(source.Target) ?? throw new SourceException("The log file is missing.");
        var generation = file.CreationTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        var previous = context.Previous;
        var sameFile = previous is not null && previous.Detail == generation && previous.Cursor <= file.Length;
        var offset = sameFile ? previous!.Cursor ?? 0 : 0;
        var (text, cursor) = await Tail(file, offset, token, completeLines: true);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var pattern = source.Argument.Length > 0 ? Conditions.Pattern(source.Argument) : source.Mode switch
        {
            "Error" => Conditions.Pattern(@"\b(error|fatal|exception|failed)\b"),
            "Completion" => Conditions.Pattern(@"\b(done|completed|finished|success)\b"),
            "Number" => Conditions.Pattern(@"([-+]?\d+(?:\.\d+)?)"),
            _ => null
        };
        var line = lines.LastOrDefault(line => pattern is null || pattern.IsMatch(line));
        if (line is null)
        {
            if (sameFile)
                return previous! with { Cursor = cursor };
            return new("No matching lines", Present: false, Link: file.FullName, Detail: generation, Cursor: cursor);
        }
        double? value = null;
        if (source.Mode == "Number" && pattern is not null)
        {
            var match = pattern.Match(line);
            if (Observation.TryNumber(match.Groups.Count > 1 ? match.Groups[1].Value : match.Value, out var number)) value = number;
        }
        return new(SourceSafety.Clip(line), value, true, $"{generation}/{cursor}", file.FullName, generation, cursor);
    }

    private static async Task<Observation> ReadTraining(Source source, CancellationToken token)
    {
        var file = Inspect(source.Target) ?? throw new SourceException("The metrics file is missing.");
        if (source.Mode == "JSON" && file.Length > MaxRead) throw new SourceException("The JSON metrics file exceeds 512 KB.");
        var (text, _) = await Tail(file, 0, token);
        if (string.IsNullOrWhiteSpace(text)) throw new SourceException("The metrics file is empty.");
        if (source.Mode == "CSV")
        {
            var (header, _) = await Tail(file, 0, token, limit: 16384, readFromStart: true);
            var fields = Csv(header.Split('\n')[0]);
            var index = Array.FindIndex(fields, item => item.Equals(source.Argument, StringComparison.OrdinalIgnoreCase));
            var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2 && file.Length <= MaxRead) throw new SourceException("Waiting for the first CSV metric.");
            var values = Csv(lines[^1]);
            if (index < 0 || index >= values.Length) throw new SourceException("The CSV field is missing.", unavailable: false);
            return ValueParsing.Value(values[index]) with { Link = file.FullName };
        }
        if (source.Mode is "JSONL" or "Progress")
            text = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Last();
        using var json = JsonDocument.Parse(text);
        if (source.Mode == "Progress")
        {
            if (!json.RootElement.TryGetProperty("epoch", out var epoch) || !epoch.TryGetDouble(out var current)
                || !json.RootElement.TryGetProperty("total_epochs", out var maximum) || !maximum.TryGetDouble(out var total) || total <= 0)
                throw new SourceException("Progress needs numeric epoch and total_epochs fields.");
            return Observation.Numeric(Math.Clamp(current / total * 100, 0, 100), "%") with { Link = file.FullName };
        }
        return ValueParsing.JsonValue(json.RootElement, source.Argument) with { Link = file.FullName };
    }

    private static string[] Csv(string row) =>
        Regex.Matches(row, """(?:^|,)(?:"((?:[^"]|"")*)"|([^,]*))""", RegexOptions.None, TimeSpan.FromMilliseconds(150))
            .Select(match => (match.Groups[1].Success ? match.Groups[1].Value.Replace("\"\"", "\"") : match.Groups[2].Value).Trim()).ToArray();

    private static bool Stable(FileInfo file)
    {
        if (DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromSeconds(2)) return false;
        try { using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); return true; }
        catch (IOException) { return false; }
    }

    private static string FileIdentity(FileInfo file) => $"{file.FullName}|{file.LastWriteTimeUtc.Ticks}|{file.Length}";

    private static async Task<(string Text, long Cursor)> Tail(FileInfo file, long offset, CancellationToken token,
        bool completeLines = false, int limit = MaxRead, bool readFromStart = false)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var minimumOffset = readFromStart ? 0 : Math.Max(0, stream.Length - limit);
        var start = Math.Clamp(offset, minimumOffset, stream.Length);
        stream.Position = start;
        var buffer = new byte[(int)Math.Min(limit, stream.Length - start)];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
        if (completeLines)
            read = buffer.AsSpan(0, read).LastIndexOf((byte)'\n') + 1;
        var first = start == 0 && buffer.AsSpan(0, read).StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        if (minimumOffset > offset) first = buffer.AsSpan(0, read).IndexOf((byte)'\n') + 1;
        return (Encoding.UTF8.GetString(buffer, first, read - first), start + read);
    }

    public static Observation TextValue(string text, string? link = null)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return new(SourceSafety.Clip(text), Present: text.Length > 0, Identity: hash, Link: link, Detail: SourceSafety.Clip(text, 16384));
    }
}

public static class ValueParsing
{
    public static Observation Value(string value) =>
        Observation.TryNumber(value, out var number) ? new(SourceSafety.Clip(value), number) :
        bool.TryParse(value, out var present) ? new(value, Present: present) : new(SourceSafety.Clip(value));

    public static Observation JsonValue(JsonElement value, string path)
    {
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(part, out var field)) value = field;
            else if (value.ValueKind == JsonValueKind.Array && int.TryParse(part, out var index) && index >= 0 && index < value.GetArrayLength()) value = value[index];
            else throw new SourceException("The configured JSON path is missing.");
        }
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) throw new SourceException("The configured JSON value is unavailable.");
        return Value(value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText());
    }

    public static double Price(string value)
    {
        var match = Conditions.Pattern(@"[-+]?\d[\d.,\u00a0 ]*").Match(value);
        var text = match.Value.Trim().Replace(" ", "").Replace("\u00a0", "");
        var comma = text.LastIndexOf(',');
        var dot = text.LastIndexOf('.');
        if (comma > dot && text.Length - comma == 3)
            text = text.Replace(".", "").Replace(',', '.');
        else text = text.Replace(",", "");
        if (!Observation.TryNumber(text, out var price)) throw new SourceException("No recognizable number was found.");
        return price;
    }
}

public sealed class FileSubscriptions(Scheduler scheduler) : IDisposable
{
    private readonly Dictionary<Guid, (Source Source, FileSystemWatcher Watcher)> watchers = new();

    public void Synchronize(IEnumerable<WatchEntry> entries)
    {
        var desired = entries.Where(e => e.Status.Enabled && e.Config.Source.Kind is SourceKind.File or SourceKind.Folder or SourceKind.Log or SourceKind.Training)
            .ToDictionary(e => e.Config.Id, e => e.Config.Source);
        foreach (var id in watchers.Keys.Where(id => !desired.TryGetValue(id, out var source) || source != watchers[id].Source).ToArray())
        {
            watchers[id].Watcher.Dispose();
            watchers.Remove(id);
        }
        foreach (var (id, source) in desired.Where(pair => !watchers.ContainsKey(pair.Key)))
        {
            try
            {
                var fullPath = Path.GetFullPath(source.Target);
                var folder = source.Kind == SourceKind.Folder ? fullPath : Path.GetDirectoryName(fullPath);
                if (!Directory.Exists(folder)) continue;
                var watcher = new FileSystemWatcher(folder!, source.Kind == SourceKind.Folder ? "*" : Path.GetFileName(fullPath))
                {
                    IncludeSubdirectories = source.Kind == SourceKind.Folder && source.Extra.Contains("recursive", StringComparison.OrdinalIgnoreCase),
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                watcher.Changed += (_, _) => scheduler.Hint(id);
                watcher.Created += (_, _) => scheduler.Hint(id);
                watcher.Deleted += (_, _) => scheduler.Hint(id);
                watcher.Renamed += (_, _) => scheduler.Hint(id);
                watcher.Error += (_, _) => scheduler.Hint(id);
                try { watcher.EnableRaisingEvents = true; }
                catch { watcher.Dispose(); throw; }
                watchers.Add(id, (source, watcher));
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // Periodic reconciliation still checks targets when notifications are unavailable.
            }
        }
    }

    public void Dispose()
    {
        foreach (var (_, watcher) in watchers.Values) watcher.Dispose();
        watchers.Clear();
    }
}

