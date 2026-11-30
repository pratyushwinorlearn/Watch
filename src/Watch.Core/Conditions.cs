using System.Text.RegularExpressions;

namespace Watch.Core;

public static class Conditions
{
    public static Regex Pattern(string expression) =>
        new(expression, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(150));

    public static bool IsNumeric(RuleKind kind) =>
        kind is RuleKind.Greater or RuleKind.AtLeast or RuleKind.Less or RuleKind.AtMost or RuleKind.Crossed or RuleKind.PercentChanged;

    public static bool IsPulse(RuleKind kind) =>
        kind is RuleKind.Changed or RuleKind.Increased or RuleKind.Decreased or RuleKind.Appeared or RuleKind.Disappeared
        or RuleKind.Crossed or RuleKind.PercentChanged;

    public static bool Evaluate(Rule rule, Observation? previous, Observation value, bool latched = false)
    {
        var oldNumber = previous?.Number;
        var number = value.Number;
        var comparison = string.Equals(value.Text.Trim(), rule.Operand.Trim(), StringComparison.OrdinalIgnoreCase);
        Observation.TryNumber(rule.Operand, out var threshold);
        var margin = latched ? rule.Hysteresis : 0;
        return rule.Kind switch
        {
            RuleKind.Changed => previous is not null &&
                !string.Equals(previous.Identity ?? previous.Text, value.Identity ?? value.Text, StringComparison.Ordinal),
            RuleKind.Increased => number.HasValue && oldNumber.HasValue && number > oldNumber,
            RuleKind.Decreased => number.HasValue && oldNumber.HasValue && number < oldNumber,
            RuleKind.Equals => comparison || (Observation.TryNumber(rule.Operand, out _) && number == threshold),
            RuleKind.NotEquals => !Evaluate(rule with { Kind = RuleKind.Equals }, previous, value),
            RuleKind.Greater => number > threshold - margin,
            RuleKind.AtLeast => number >= threshold - margin,
            RuleKind.Less => number < threshold + margin,
            RuleKind.AtMost => number <= threshold + margin,
            RuleKind.Contains => value.Text.Contains(rule.Operand, StringComparison.OrdinalIgnoreCase),
            RuleKind.NotContains => !value.Text.Contains(rule.Operand, StringComparison.OrdinalIgnoreCase),
            RuleKind.Regex => Pattern(rule.Operand).IsMatch(value.Detail ?? value.Text),
            RuleKind.Appeared => previous?.Present == false && value.Present == true,
            RuleKind.Disappeared => previous?.Present == true && value.Present == false,
            RuleKind.Completed => value.Present == true || value.Text.Equals("success", StringComparison.OrdinalIgnoreCase)
                || value.Text.Equals("completed", StringComparison.OrdinalIgnoreCase) || number >= 100,
            RuleKind.Failed => value.Text.Equals("failure", StringComparison.OrdinalIgnoreCase)
                || value.Text.Equals("failed", StringComparison.OrdinalIgnoreCase)
                || value.Text.Equals("error", StringComparison.OrdinalIgnoreCase),
            RuleKind.Crossed => oldNumber.HasValue && number.HasValue &&
                ((oldNumber < threshold && number >= threshold) || (oldNumber > threshold && number <= threshold)),
            RuleKind.PercentChanged => oldNumber is not (null or 0) && number.HasValue &&
                Math.Abs((number.Value - oldNumber.Value) / oldNumber.Value * 100) >= Math.Abs(threshold),
            _ => false
        };
    }

    public static (WatchStatus Status, bool Triggered) Apply(WatchConfig config, WatchStatus old, Observation value, DateTimeOffset now)
    {
        var pulse = IsPulse(config.Rule.Kind);
        var wasPending = old.Pending && !old.Latched;
        var match = Evaluate(config.Rule, old.Current, value, !pulse && old.Latched);
        if (pulse && wasPending && !match && old.Current is not null)
            match = Equals(old.Current.Identity ?? old.Current.Text, value.Identity ?? value.Text);
        var sameValue = Equals(old.Current?.Identity ?? old.Current?.Text, value.Identity ?? value.Text);
        var keepPending = !pulse || sameValue;
        var matches = match ? Math.Min(20, (keepPending ? old.Matches : 0) + 1) : 0;
        var matchedSince = match ? (keepPending ? old.MatchedSince : null) ?? now : (DateTimeOffset?)null;
        var eventSource = config.Source.Kind is SourceKind.GitHub or SourceKind.Log ||
            (config.Source.Kind == SourceKind.File && config.Source.Mode == "Download complete");
        var identityChanged = eventSource && value.Identity is not null && value.Identity != old.LastIdentity;
        var distinct = pulse ? !(old.Latched && old.Current?.Identity == value.Identity && old.Current?.Text == value.Text)
            : !old.Latched || identityChanged;
        var mature = match && matches >= config.Rule.Samples &&
            now - matchedSince >= TimeSpan.FromSeconds(config.Rule.DurationSeconds);
        var baselineOnly = old.Current is null;
        var cooldown = old.Triggered is { } last && now - last < TimeSpan.FromSeconds(config.CooldownSeconds);
        var trigger = mature && distinct && !baselineOnly && !cooldown;
        var latched = match && (trigger || baselineOnly || (!distinct && old.Latched));
        var pending = match && (!mature || (distinct && cooldown));
        var stableChecks = sameValue && !pending ? Math.Min(4, old.StableChecks + 1) : 0;
        var interval = (config.Source.Kind == SourceKind.BrowserTab || config.Source.Kind == SourceKind.Screen && config.Source.Mode == QuickRequest.SourceMode) &&
            config.Rule is { Kind: RuleKind.Changed, Samples: > 1 } && !pending
            ? Math.Max(config.IntervalSeconds, 4 + stableChecks) : config.IntervalSeconds;
        return (old with
        {
            State = trigger && config.Once ? WatchState.Completed : mature ? WatchState.Satisfied : WatchState.Active,
            Current = value,
            Previous = sameValue ? old.Previous : old.Current,
            Checked = now,
            Next = trigger && config.Once ? null : now.AddSeconds(interval),
            Triggered = trigger ? now : old.Triggered,
            Error = null,
            Failures = 0,
            Latched = latched,
            Matches = matches,
            MatchedSince = matchedSince,
            Pending = pending && !latched,
            LastIdentity = latched ? value.Identity : old.LastIdentity,
            StableChecks = stableChecks
        }, trigger);
    }

    public static WatchStatus Failure(WatchConfig config, WatchStatus old, SourceException error, DateTimeOffset now)
    {
        var failures = Math.Min(100, old.Failures + 1);
        var backoff = failures <= config.Retries
            ? Math.Min(3600, config.IntervalSeconds * Math.Pow(2, failures))
            : Math.Max(60, config.IntervalSeconds);
        if ((config.Source.Kind == SourceKind.BrowserTab || config.Source.Kind == SourceKind.Screen && config.Source.Mode == QuickRequest.SourceMode) && error.Unavailable)
            backoff = Math.Clamp(3 + failures * 2, 5, 21);
        return old with
        {
            State = error.Authentication ? WatchState.Authentication :
                error.Unavailable ? WatchState.Unavailable : WatchState.Error,
            Checked = now,
            Next = now.AddSeconds(Math.Max(backoff, error.RetryAfter?.TotalSeconds ?? 0)),
            Error = error.Message,
            Failures = failures,
            Pending = false,
            Matches = 0,
            StableChecks = 0,
            MatchedSince = null
        };
    }
}

