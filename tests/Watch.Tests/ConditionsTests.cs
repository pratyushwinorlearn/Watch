using Watch.Core;
using Xunit;

namespace Watch.Tests;

public sealed class ConditionsTests
{
    [Theory]
    [InlineData(RuleKind.Changed, "", true)]
    [InlineData(RuleKind.Increased, "", true)]
    [InlineData(RuleKind.Decreased, "", false)]
    [InlineData(RuleKind.Equals, "100", true)]
    [InlineData(RuleKind.NotEquals, "100", false)]
    [InlineData(RuleKind.Greater, "100", false)]
    [InlineData(RuleKind.AtLeast, "100", true)]
    [InlineData(RuleKind.Less, "100", false)]
    [InlineData(RuleKind.AtMost, "100", true)]
    [InlineData(RuleKind.Contains, "100", true)]
    [InlineData(RuleKind.NotContains, "100", false)]
    [InlineData(RuleKind.Regex, @"\d+%", true)]
    [InlineData(RuleKind.Appeared, "", true)]
    [InlineData(RuleKind.Disappeared, "", false)]
    [InlineData(RuleKind.Completed, "", true)]
    [InlineData(RuleKind.Failed, "", false)]
    [InlineData(RuleKind.Crossed, "99", true)]
    [InlineData(RuleKind.PercentChanged, "50", true)]
    public void EvaluatesSupportedRules(RuleKind kind, string operand, bool expected)
    {
        var previous = new Observation("50%", 50, false);
        var current = new Observation("100%", 100, true);
        Assert.Equal(expected, Conditions.Evaluate(new(kind, operand), previous, current));
    }

    [Fact]
    public void InitiallyTrueConditionStaysQuietWithStabilityChecks()
    {
        var now = DateTimeOffset.UtcNow;
        var config = Config(new(RuleKind.Greater, "90", 5, 2));
        var (baseline, first) = Conditions.Apply(config, new(), Observation.Numeric(95), now);
        var (same, second) = Conditions.Apply(config, baseline, Observation.Numeric(95), now.AddSeconds(1));
        Assert.False(first);
        Assert.False(second);
        Assert.Equal(WatchState.Satisfied, same.State);
        var (hysteresis, oscillated) = Conditions.Apply(config, same, Observation.Numeric(88), now.AddSeconds(2));
        Assert.False(oscillated);
        Assert.Equal(WatchState.Satisfied, hysteresis.State);
        var (unlatched, _) = Conditions.Apply(config, hysteresis, Observation.Numeric(84), now.AddSeconds(3));
        var (one, started) = Conditions.Apply(config, unlatched, Observation.Numeric(96), now.AddSeconds(4));
        var (_, triggered) = Conditions.Apply(config, one, Observation.Numeric(96), now.AddSeconds(5));
        Assert.False(started);
        Assert.True(triggered);
    }

    [Fact]
    public void StableChangesRespectCooldownAndFinishOneTimeWatches()
    {
        var now = DateTimeOffset.UtcNow;
        var config = Config(new(RuleKind.Changed, Samples: 2)) with { Once = true, CooldownSeconds = 30 };
        var baseline = new WatchStatus(Current: new("old"), Triggered: now);
        var (one, first) = Conditions.Apply(config, baseline, new("new"), now.AddSeconds(1));
        var (two, second) = Conditions.Apply(config, one, new("new"), now.AddSeconds(2));
        var (done, later) = Conditions.Apply(config, two, new("new"), now.AddSeconds(31));
        Assert.False(first);
        Assert.False(second);
        Assert.True(later);
        Assert.Equal(WatchState.Completed, done.State);
        Assert.Null(done.Next);
    }

    [Fact]
    public void ContentChangesDoNotRetriggerAnAlreadyMatchedContainsRule()
    {
        var first = new Observation("In stock at 10", Identity: "one");
        var second = new Observation("In stock at 11", Identity: "two");
        var watch = Config(new(RuleKind.Contains, "In stock"), new(SourceKind.Website, "https://example.com", "Text"));
        var (baseline, _) = Conditions.Apply(watch, new(), first, DateTimeOffset.UtcNow);
        Assert.False(Conditions.Apply(watch, baseline, second, DateTimeOffset.UtcNow).Triggered);
    }

    [Fact]
    public void DifferentGitHubRunCanMatchTheSameResult()
    {
        var watch = Config(new(RuleKind.Completed), new(SourceKind.GitHub, "owner/repo", "Successful run")) with { IntervalSeconds = 30 };
        var (baseline, _) = Conditions.Apply(watch, new(), new("success", Present: true, Identity: "1"), DateTimeOffset.UtcNow);
        var (next, triggered) = Conditions.Apply(watch, baseline, new("success", Present: true, Identity: "2"), DateTimeOffset.UtcNow);
        Assert.True(triggered);
        Assert.False(Conditions.Apply(watch, next, new("success", Present: true, Identity: "2"), DateTimeOffset.UtcNow).Triggered);
    }

    [Fact]
    public void FailuresPreserveLastGoodSampleAndRespectRetryAfter()
    {
        var now = DateTimeOffset.UtcNow;
        var config = Config(new(RuleKind.Changed));
        var old = new WatchStatus(Current: new("good"));
        var failed = Conditions.Failure(config, old, new SourceException("limited", retryAfter: TimeSpan.FromMinutes(3)), now);
        Assert.Equal(WatchState.Unavailable, failed.State);
        Assert.Same(old.Current, failed.Current);
        Assert.Equal(now.AddMinutes(3), failed.Next);
        Assert.Equal(1, failed.Failures);
    }

    [Theory]
    [InlineData("₹4,999.50", 4999.5)]
    [InlineData("€ 1.234,56", 1234.56)]
    [InlineData("1 234,56 €", 1234.56)]
    [InlineData("12,34,567.89", 1234567.89)]
    public void ParsesPrices(string text, double value) => Assert.Equal(value, ValueParsing.Price(text));

    [Fact]
    public void ValidatesConfigurationAndNetworkNavigation()
    {
        Assert.Throws<ArgumentException>(() => SourceSafety.HttpUri("https://user:secret@example.com"));
        Assert.Throws<ArgumentException>(() => SourceSafety.HttpUri("file:///etc/hosts"));
        Assert.Throws<ArgumentException>(() => SourceSafety.HttpUri("http://example.com", true));
        Assert.Equal("https://example.com/path", SourceSafety.PublicHttpLink(new("https://example.com/path?token=secret#private")));
        Assert.Throws<ArgumentException>(() => Config(new(RuleKind.Greater, "NaN")).Validate());
        Assert.Throws<ArgumentException>(() => (Config(new(RuleKind.Changed)) with { IntervalSeconds = 0 }).Validate());
    }

    internal static WatchConfig Config(Rule rule, Source? source = null) =>
        new(Guid.NewGuid(), "Fixture watch", source ?? new(SourceKind.File, Path.GetTempFileName(), "Text"), rule,
            Created: DateTimeOffset.UtcNow);
}

