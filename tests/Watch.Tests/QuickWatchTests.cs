using Watch.Core;
using Xunit;

namespace Watch.Tests;

public sealed class QuickWatchTests
{
    [Theory]
    [InlineData("", QuickIntent.Meaningful, "")]
    [InlineData("Tell me when this finishes.", QuickIntent.Finished, "")]
    [InlineData("Tell me when an error occurs.", QuickIntent.Error, "")]
    [InlineData("Tell me when this number changes.", QuickIntent.NumberChanged, "")]
    [InlineData("Tell me when this reaches 100%.", QuickIntent.AtLeast, "100")]
    [InlineData("Tell me when this product becomes available.", QuickIntent.Available, "")]
    [InlineData("Tell me when this terminal produces new output.", QuickIntent.NewOutput, "")]
    [InlineData("Tell me when this button becomes clickable.", QuickIntent.EnabledControl, "")]
    [InlineData("Tell me when “Results published” appears.", QuickIntent.TextAppears, "Results published")]
    [InlineData("any change", QuickIntent.AnyChange, "")]
    public void InterpretsSupportedInstructions(string instruction, QuickIntent intent, string operand)
    {
        Assert.Equal(new QuickRequest(intent, operand), QuickRequest.Parse(instruction));
    }

    [Theory]
    [InlineData("Tell me when this website announces the results.")]
    [InlineData("Tell me when the value drops below 50.")]
    [InlineData("Tell me when there are no errors.")]
    public void UnsupportedInstructionsRequireAnExplicitFallback(string instruction) =>
        Assert.Null(QuickRequest.Parse(instruction));

    [Fact]
    public void IgnoresTerminalPromptClockCursorAndSpinner()
    {
        var intent = new QuickRequest(QuickIntent.Meaningful);
        var old = Read(intent, "10:23:01\nLoading...\nBuild step 1\nPS C:\\src> private input", terminal: true);
        var same = Read(intent, "10:24:01\nLoading /\nBuild step 1▏\nPS C:\\src> another command", old, terminal: true);
        Assert.Equal(old.Identity, same.Identity);
        Assert.DoesNotContain("private input", old.Detail);
        Assert.DoesNotContain("another command", same.Detail);
        var next = Read(intent, "Build step 1\nBuild step 2", same, terminal: true);
        Assert.NotEqual(same.Identity, next.Identity);
        Assert.Equal("New output", next.EventTitle);
    }

    [Fact]
    public void TerminalErrorRetainsItsClassificationThroughDebounce()
    {
        var intent = new QuickRequest(QuickIntent.Meaningful);
        var old = Read(intent, "Building project", terminal: true);
        var next = Read(intent, "Building project\nerror: compiler failed", old, terminal: true);
        var stable = Read(intent, "Building project\nerror: compiler failed", next, terminal: true);
        Assert.Equal(EventTone.Error, next.Tone);
        Assert.Equal(EventTone.Error, stable.Tone);
        Assert.Equal("One new error line is visible.", stable.EventSummary);
    }

    [Fact]
    public void AMethodSwitchDoesNotCauseAnAlert()
    {
        var intent = new QuickRequest(QuickIntent.Meaningful);
        var old = QuickChanges.Read(intent, new("UI Automation", "Window text"), null, false);
        var newCaptureMethod = QuickChanges.Read(intent, new("OCR", "Slightly different transcription"), old, false);
        var unchanged = QuickChanges.Read(intent, new("OCR", "Slightly different transcription"), newCaptureMethod, false);
        var actualChange = QuickChanges.Read(intent, new("OCR", "Page updated"), unchanged, false);
        Assert.Equal(old.Identity, unchanged.Identity);
        Assert.NotEqual(unchanged.Identity, actualChange.Identity);
    }

    [Fact]
    public void ObservesRequestedErrorAndCompletionWithoutHistoricalRepeats()
    {
        var error = new QuickRequest(QuickIntent.Error);
        var baseline = Read(error, "error: previous run");
        var same = Read(error, "error: previous run\nworking", baseline);
        Assert.Equal(baseline.Identity, same.Identity);
        var next = Read(error, "error: previous run\nerror: next run", same);
        Assert.NotEqual(same.Identity, next.Identity);
        Assert.Equal(EventTone.Error, next.Tone);
        Assert.Equal(next.Identity, Read(error, "0 errors", next).Identity);

        var finished = new QuickRequest(QuickIntent.Finished);
        var running = Read(finished, "Not completed");
        var done = Read(finished, "Progress 100%", running);
        Assert.NotEqual(running.Identity, done.Identity);
        Assert.Equal(EventTone.Success, done.Tone);
    }

    [Fact]
    public void RequiresAnUnambiguousNumberAndDetectsThreshold()
    {
        var intent = new QuickRequest(QuickIntent.AtLeast, "100");
        Assert.Throws<SourceException>(() => Read(intent, "15 of 20"));
        var running = Read(intent, "Epoch 30 · 70%");
        var done = Read(intent, "Epoch 35 · 100%", running);
        Assert.Equal(70, running.Number);
        Assert.Equal(100, done.Number);
        Assert.True(Conditions.Evaluate(intent.Rule, running, done));
    }

    [Fact]
    public void ImageComparisonIgnoresSmallChanges()
    {
        var intent = new QuickRequest(QuickIntent.Meaningful);
        var old = QuickChanges.Read(intent, new("OCR", "", 0), null, false);
        var subtle = QuickChanges.Read(intent, new("OCR", "", 0xff), old, false);
        var meaningful = QuickChanges.Read(intent, new("OCR", "", 0xffff), subtle, false);
        Assert.Equal(old.Identity, subtle.Identity);
        Assert.NotEqual(subtle.Identity, meaningful.Identity);
        Assert.Equal(EventTone.Neutral, meaningful.Tone);
    }

    [Fact]
    public void DisabledButtonDoesNotTriggerUntilItBecomesEnabled()
    {
        var intent = new QuickRequest(QuickIntent.EnabledControl);
        var off = QuickChanges.Read(intent, new("UI Automation", "Start", EnabledButton: false), null, false);
        var on = QuickChanges.Read(intent, new("UI Automation", "Start", EnabledButton: true), off, false);
        Assert.NotEqual(off.Identity, on.Identity);
        Assert.Equal("Button is enabled", on.EventTitle);
        var offAgain = QuickChanges.Read(intent, new("UI Automation", "Start", EnabledButton: false), on, false);
        var onAgain = QuickChanges.Read(intent, new("UI Automation", "Start", EnabledButton: true), offAgain, false);
        Assert.NotEqual(offAgain.Identity, onAgain.Identity);
    }

    [Fact]
    public void GlobalPhoneSwitchSuppressesOnlyRemoteNotifications()
    {
        var settings = new NotificationSettings(Channel.Island | Channel.Ntfy | Channel.Telegram, PhoneAlerts: false);
        Assert.True(settings.Allows(Channel.Island, DateTimeOffset.Now));
        Assert.False(settings.Allows(Channel.Ntfy, DateTimeOffset.Now));
        Assert.False(settings.Allows(Channel.Telegram, DateTimeOffset.Now));
    }

    [Fact]
    public void AStableQuickWatchBacksOffAndRetainsTheLastDistinctValue()
    {
        var now = DateTimeOffset.UtcNow;
        var config = new WatchConfig(Guid.NewGuid(), "QA", new(SourceKind.Screen, "1,1,50,50", QuickRequest.SourceMode),
            new QuickRequest(QuickIntent.Meaningful).Rule, IntervalSeconds: 4);
        var (first, _) = Conditions.Apply(config, new(), new("Original"), now);
        var (still, _) = Conditions.Apply(config, first, new("Original"), now.AddSeconds(4));
        Assert.Equal(now.AddSeconds(9), still.Next);
        var (newText, triggered) = Conditions.Apply(config, still, new("Updated"), now.AddSeconds(9));
        Assert.False(triggered);
        Assert.Equal(now.AddSeconds(13), newText.Next);
        var (mature, matured) = Conditions.Apply(config, newText, new("Updated"), now.AddSeconds(13));
        Assert.True(matured);
        Assert.Equal("Original", mature.Previous?.Text);
    }

    private static Observation Read(QuickRequest request, string text, Observation? previous = null, bool terminal = false) =>
        QuickChanges.Read(request, new("OCR", text), previous, terminal);
}

