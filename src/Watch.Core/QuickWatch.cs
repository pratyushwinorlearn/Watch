using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Watch.Core;

public enum QuickIntent { Meaningful, AnyChange, NewOutput, Finished, Error, NumberChanged, AtLeast, Available, TextAppears, EnabledControl }

public sealed record QuickRequest(QuickIntent Intent, string Operand = "")
{
    public const string SourceMode = "Automatic";
    public Rule Rule => Intent == QuickIntent.AtLeast ? new(RuleKind.AtLeast, Operand)
        : new(RuleKind.Changed, Samples: Intent == QuickIntent.Meaningful ? 2 : 1);

    public int Cadence => Intent == QuickIntent.Meaningful ? 4 : 3;

    public string Label => Intent switch
    {
        QuickIntent.Meaningful => "Meaningful changes",
        QuickIntent.AnyChange => "Any content change",
        QuickIntent.NewOutput => "New visible output",
        QuickIntent.Finished => "Visible completion text or 100%",
        QuickIntent.Error => "New visible errors",
        QuickIntent.NumberChanged => "Number changes",
        QuickIntent.AtLeast => $"Reaches {Operand}",
        QuickIntent.Available => "Visible availability",
        QuickIntent.TextAppears => $"Text appears: {Operand}",
        QuickIntent.EnabledControl => "A selected button becomes enabled",
        _ => "Content changes"
    };

    public static QuickRequest? Parse(string instruction)
    {
        var input = instruction.Trim().TrimEnd('.', '?', '!');
        if (input.Length > 220) return null;
        if (input.Length == 0) return new(QuickIntent.Meaningful);
        var quoted = Regex.Match(input, """\b(?:appears?|shows?|shows? up|contains?|says?)\s*[: ]?\s*["“]([^"”]{1,140})["”]""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!quoted.Success)
            quoted = Regex.Match(input, """["“]([^"”]{1,140})["”]\s+(?:appears?|is shown|shows? up)\b""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (quoted.Success) return new(QuickIntent.TextAppears, quoted.Groups[1].Value.Trim());
        var threshold = Conditions.Pattern(@"\b(?:reach(?:es)?|hit(?:s)?|at least|gets to)\s+([-+]?\d+(?:\.\d+)?)\s*(%)?\s*\z").Match(input);
        if (threshold.Success) return new(QuickIntent.AtLeast, threshold.Groups[1].Value);
        if (Conditions.Pattern(@"\b(?:exceeds?|above|below|less than|greater than|drops? to|falls? to|at most|exactly|at most)\b").IsMatch(input))
            return null;
        if (Conditions.Pattern(@"\b(?:without|no|zero|never)\s+(?:an?\s+)?(?:errors?|exceptions?|failures?)\b").IsMatch(input))
            return null;
        if (Conditions.Pattern(@"\b(?:clickable|enabled|can click)\b").IsMatch(input)) return new(QuickIntent.EnabledControl);
        if (Conditions.Pattern(@"\b(?:back in stock|in stock|becomes? available|is available)\b").IsMatch(input)) return new(QuickIntent.Available);
        if (Conditions.Pattern(@"\b(?:any change|anything changes|every change)\b").IsMatch(input)) return new(QuickIntent.AnyChange);
        if (Conditions.Pattern(@"\b(?:error|errors|fail(?:s|ed|ure)?|exception|crash(?:es)?)\b").IsMatch(input)) return new(QuickIntent.Error);
        if (Conditions.Pattern(@"\b(?:finish(?:es|ed)?|done|complet(?:e|es|ed|ion)|succeed(?:s|ed)?)\b").IsMatch(input)) return new(QuickIntent.Finished);
        if (Conditions.Pattern(@"\b(?:number|percentage|price|value)\b.*\bchanges?\b").IsMatch(input)) return new(QuickIntent.NumberChanged);
        if (Conditions.Pattern(@"\b(?:new (?:output|lines?|text)|prints? (?:something|more)|terminal (?:updates|produces))\b").IsMatch(input))
            return new(QuickIntent.NewOutput);
        if (Conditions.Pattern(@"^(?:tell me when )?(?:this |the content |it )?changes?\z").IsMatch(input)) return new(QuickIntent.Meaningful);
        return null;
    }
}

public enum EventTone { Neutral, Success, Error }

public sealed record SelectionContent(string Method, string Text, ulong? ImageFingerprint = null,
    double? Number = null, bool? EnabledButton = null);

public static class QuickChanges
{
    public const string VisibleScreen = "Visible screen";
    private static readonly Regex Clock = Conditions.Pattern(@"^\s*(?:\[?\d{1,2}:\d{2}(?::\d{2})?\]?\s*(?:am|pm)?\s*)+$");
    private static readonly Regex Prompt = Conditions.Pattern(@"^(?:(?:PS\s+)?[a-z]:\\[^>]{0,220}>.*|[^\s@]+@[^:\s]+:[^$#]{0,220}[$#].*|(?:PS\s+)?[~.]?[/\\][^>$]{0,160}[>$].*|\s*[$>%❯➜]\s*.*)\z");
    private static readonly Regex Progress = Conditions.Pattern(@"^\s*(?:(?:loading|waiting|working|connecting)[.\s…|/\\-]*|[\s…|/\\_█░▒▓-]{1,24})\s*\z");
    private static readonly Regex Errors = Conditions.Pattern(@"\b(?:error|errors|failed|failure|fatal|exception|traceback|panic)\b");
    private static readonly Regex NoErrors = Conditions.Pattern(@"\b(?:0|zero|no)\s+errors?\b|\berrors?\s*[:=]\s*0\b");
    private static readonly Regex Finished = Conditions.Pattern(@"\b(?:finished|completed|complete|successful(?:ly)?|succeeded|all tests passed|build passed|done)\b|(?<![\d.])100(?:\.0+)?\s*%");
    private static readonly Regex Unfinished = Conditions.Pattern(@"\b(?:not yet|not|isn.t|will be|pending)\s+(?:complete|completed|finished|done|successful)\b");
    private static readonly Regex Available = Conditions.Pattern(@"\b(?:in stock|available now|currently available|add to (?:cart|basket)|buy now)\b");
    private static readonly Regex Unavailable = Conditions.Pattern(@"\b(?:out of stock|sold out|unavailable|not available|coming soon)\b");
    private static readonly Regex Number = Conditions.Pattern(@"(?<![\w.])[-+]?\d+(?:(?:,\d{3})+)?(?:\.\d+)?(?![\w.])");
    private static readonly Regex Horizontal = Conditions.Pattern(@"[\t\p{Zs}]+");
    private static readonly Regex Cursor = Conditions.Pattern(@"[▏▎▐▌█▊▉\u200b\u200c\u2060]+\s*\z");

    private sealed record Sample(string Method, string Key, string? Anchor, ulong? Image, string Text, string? Marker,
        string? Title = null, string? Summary = null, EventTone Tone = EventTone.Neutral);

    public static Observation Read(QuickRequest request, SelectionContent content, Observation? previous, bool terminal)
    {
        var old = Parse(previous?.Detail);
        var lines = Normalize(content.Text, terminal, request.Intent == QuickIntent.AnyChange);
        var seen = string.Join('\n', lines);
        if (request.Intent is QuickIntent.NumberChanged or QuickIntent.AtLeast)
        {
            var value = content.Number ?? ExtractNumber(seen, request.Intent == QuickIntent.AtLeast);
            if (value is null) throw new SourceException("Select just one number or a progress indicator.");
            var valueText = value.Value.ToString("0.##", CultureInfo.InvariantCulture);
            var reached = request.Intent == QuickIntent.AtLeast;
            var sample = new Sample(content.Method, valueText, null, null, seen, null,
                reached ? "Target reached" : "Number changed",
                reached ? $"The selected value reached {valueText}." : $"The selected value is now {valueText}.",
                reached ? EventTone.Success : EventTone.Neutral);
            return Build(sample, valueText, value);
        }

        if (request.Intent == QuickIntent.EnabledControl)
        {
            if (content.EnabledButton is not { } enabled)
                throw new SourceException("Select one button that Windows accessibility can read.");
            var value = enabled ? "Button enabled" : "Button disabled";
            var becameEnabled = enabled && old is not null && old.Marker != "yes";
            var identity = becameEnabled ? Digest("enabled/" + old!.Key) : old?.Key ?? "button-baseline";
            return Build(new(content.Method, identity, null, null, value, enabled ? "yes" : null,
                "Button is enabled", "Windows accessibility reports that the selected button is enabled.", EventTone.Success), value);
        }

        var exact = request.Intent is QuickIntent.Error or QuickIntent.Finished or QuickIntent.Available or QuickIntent.TextAppears or QuickIntent.NewOutput;
        if (exact && lines.Count == 0 && content.ImageFingerprint is not null)
            throw new SourceException("No readable text was found. Keep the selected text visible.");
        var methodChanged = old is not null && old.Method != content.Method;
        var matching = request.Intent switch
        {
            QuickIntent.Error => lines.Where(line => Errors.IsMatch(line) && !NoErrors.IsMatch(line)).ToArray(),
            QuickIntent.Finished => lines.Where(line => Finished.IsMatch(line) && !Unfinished.IsMatch(line)
                && (!Errors.IsMatch(line) || NoErrors.IsMatch(line))).ToArray(),
            QuickIntent.Available => !Unavailable.IsMatch(seen) && Available.IsMatch(seen) ? ["available"] : [],
            QuickIntent.TextAppears => seen.Contains(request.Operand, StringComparison.OrdinalIgnoreCase) ? [request.Operand] : [],
            _ => []
        };

        if (exact && request.Intent != QuickIntent.NewOutput)
        {
            var marker = matching.Length > 0 ? Digest(string.Join('\n', matching.TakeLast(16))) : null;
            var newMatch = marker is not null && old is not null && marker != old.Marker;
            var key = newMatch ? Digest($"event/{marker}/{old!.Key}") : old?.Key ?? "baseline";
            var (title, summary, matchTone) = request.Intent switch
            {
                QuickIntent.Error => ("Error detected", matching.Length == 1 ? "One matching error line is visible."
                    : $"{matching.Length} matching error lines are visible.", EventTone.Error),
                QuickIntent.Finished => ("Completion detected", "Completion text or 100% is visible in the selection.", EventTone.Success),
                QuickIntent.Available => ("Availability detected", "Availability text is visible in the selection.", EventTone.Success),
                _ => ("Requested text appeared", "The selection contains the text you entered.", EventTone.Neutral)
            };
            return Build(new(content.Method, key, null, null, seen, marker, title, summary, matchTone),
                matching.Length > 0 ? SourceSafety.Clip(matching[^1], 260) : "Waiting for " + request.Label.ToLowerInvariant());
        }

        var textKey = seen.Length > 0 ? Digest(seen) : null;
        var image = content.ImageFingerprint;
        var distance = image is { } currentImage && old?.Image is { } oldImage ? BitOperations.PopCount(currentImage ^ oldImage) : 0;
        var imageChanged = distance >= (request.Intent == QuickIntent.AnyChange ? 5 : 13);
        var keyForSample = old?.Key ?? (textKey ?? image?.ToString("X16") ?? "baseline");
        var previousLines = old is null ? new HashSet<string>() : old.Text.Split('\n').ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasNewLine = lines.Any(line => !previousLines.Contains(line));
        var outputOnly = request.Intent == QuickIntent.NewOutput || (terminal && request.Intent == QuickIntent.Meaningful && lines.Count > 0);
        if (!methodChanged && old is not null)
        {
            if (textKey is not null && textKey != old.Anchor && (!outputOnly || hasNewLine))
                keyForSample = textKey;
            else if (textKey is null && old.Anchor is not null && image is null && !outputOnly)
                keyForSample = "empty-content";
            else if (textKey is null && imageChanged && request.Intent != QuickIntent.NewOutput)
                keyForSample = image!.Value.ToString("X16");
        }

        var metadata = (Title: "Selected content changed", Summary: "WATCH detected a sustained change in the selection.");
        if (outputOnly) metadata = ("New output", "New text is visible in the selection.");
        else if (textKey is null) metadata = ("Visual change detected", "The appearance of the selection changed.");
        else if (request.Intent == QuickIntent.AnyChange) metadata = ("Selected content changed", "WATCH detected a change in the selection.");
        var tone = EventTone.Neutral;
        if (outputOnly && old is not null && old.Key != keyForSample)
        {
            var newLines = lines.Where(line => !previousLines.Contains(line)).ToArray();
            var newErrors = newLines.Count(line => Errors.IsMatch(line) && !NoErrors.IsMatch(line));
            if (newErrors > 0)
            {
                metadata = ("Error detected", newErrors == 1 ? "One new error line is visible."
                    : $"{newErrors} new error lines are visible.");
                tone = EventTone.Error;
            }
            else if (newLines.Any(line => Finished.IsMatch(line) && !Unfinished.IsMatch(line)))
            {
                metadata = ("Completion detected", "New completion text is visible in the selection.");
                tone = EventTone.Success;
            }
        }
        else if (old is not null && old.Key == keyForSample && old.Title is not null && old.Summary is not null)
        {
            metadata = (old.Title, old.Summary);
            tone = old.Tone;
        }
        var state = new Sample(content.Method, keyForSample, textKey, old is null || methodChanged || imageChanged ? image : old.Image, seen,
            null, metadata.Title, metadata.Summary, tone);
        return Build(state, lines.LastOrDefault() is { } last ? SourceSafety.Clip(last, 260) : image is not null
            ? "Visual content" : "No text visible");
    }

    private static Observation Build(Sample sample, string text, double? number = null) =>
        new(text, number, Identity: sample.Key, Detail: WatchStore.Encode(sample),
            EventTitle: sample.Title, EventSummary: sample.Summary, Tone: sample.Tone);

    public static bool UsedVisibleScreen(Observation? observation) => Parse(observation?.Detail)?.Method == VisibleScreen;

    private static Sample? Parse(string? previous)
    {
        if (previous is null) return null;
        try { return WatchStore.Decode<Sample>(previous); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static List<string> Normalize(string source, bool terminal, bool any)
    {
        var result = new List<string>();
        foreach (var raw in SourceSafety.Clip(source, 10000).Replace("\r\n", "\n").Split('\n'))
        {
            var line = Horizontal.Replace(Cursor.Replace(raw.Trim(), ""), " ").Trim();
            if (line.Length == 0 || (terminal && Prompt.IsMatch(line)) || (!any && (Clock.IsMatch(line) || Progress.IsMatch(line)))) continue;
            result.Add(SourceSafety.Clip(line, 260));
        }
        return result.TakeLast(35).ToList();
    }

    private static double? ExtractNumber(string text, bool preferProgress)
    {
        var matches = Number.Matches(text).Cast<Match>().ToArray();
        if (preferProgress)
        {
            var percentages = matches.Where(match => text.AsSpan(match.Index + match.Length).TrimStart().StartsWith("%")).ToArray();
            if (percentages.Length > 0) matches = percentages;
        }
        var values = matches.Select(match => match.Value.Replace(",", "")).Distinct(StringComparer.Ordinal).ToArray();
        return values.Length == 1 && Observation.TryNumber(values[0], out var value) ? value : null;
    }

    private static string Digest(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
}

