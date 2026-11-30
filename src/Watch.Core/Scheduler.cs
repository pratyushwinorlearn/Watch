using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Watch.Core;

public sealed class Scheduler : IAsyncDisposable
{
    private readonly WatchStore store;
    private readonly Dictionary<SourceKind, ISourceAdapter> sources;
    private readonly SemaphoreSlim capacity = new(4);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> running = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> hints = new();
    private readonly CancellationTokenSource stop = new();
    private readonly TimeProvider time;
    private Task? loop;

    public event Action? Updated;
    public event Action<string>? Faulted;

    public Scheduler(WatchStore store, IEnumerable<ISourceAdapter> adapters, TimeProvider? time = null)
    {
        this.store = store;
        sources = adapters.SelectMany(adapter => adapter.Kinds.Select(kind => (kind, adapter)))
            .ToDictionary(pair => pair.kind, pair => pair.adapter);
        this.time = time ?? TimeProvider.System;
    }

    public void Start() => loop ??= Task.Run(Run);

    public void Hint(Guid id) => hints[id] = time.GetUtcNow().AddSeconds(1);

    public void Cancel(Guid id)
    {
        if (running.TryGetValue(id, out var token))
        {
            try { token.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        hints.TryRemove(id, out _);
    }

    public Task<Observation> Test(WatchConfig config, CancellationToken token = default, string? previewSecret = null) =>
        Task.Run(async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await capacity.WaitAsync(timeout.Token);
            try { return await Observe(config.Validate(), null, timeout.Token, previewSecret); }
            finally { capacity.Release(); }
        }, CancellationToken.None);

    public async Task<bool> CheckNow(Guid id)
    {
        var entry = store.Get(id);
        if (entry is null) return false;
        return await Schedule(entry, manual: true);
    }

    private async Task Run()
    {
        using var pulse = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                var now = time.GetUtcNow();
                foreach (var entry in store.List().Where(item => item.Status.Enabled)
                    .OrderBy(item => item.Status.Next ?? DateTimeOffset.MinValue))
                {
                    if (capacity.CurrentCount == 0) break;
                    var id = entry.Config.Id;
                    var eventDue = hints.TryGetValue(id, out var due) && due <= now &&
                        (entry.Status.Checked is null || now - entry.Status.Checked >= TimeSpan.FromSeconds(2)) &&
                        entry.Status.Failures == 0;
                    if (entry.Status.Next is null || entry.Status.Next <= now || eventDue)
                        _ = Schedule(entry, manual: false);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Faulted?.Invoke("Local monitoring storage is unavailable. WATCH will retry.");
            }
        } while (await pulse.WaitForNextTickAsync(stop.Token));
    }

    private async Task<bool> Schedule(WatchEntry entry, bool manual)
    {
        if (stop.IsCancellationRequested || !capacity.Wait(0)) return false;
        using var token = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        if (!running.TryAdd(entry.Config.Id, token))
        {
            capacity.Release();
            return false;
        }
        hints.TryRemove(entry.Config.Id, out _);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var observation = await Task.Run(() => Observe(entry.Config, entry.Status.Current, timeout.Token), timeout.Token);
            token.Token.ThrowIfCancellationRequested();
            var now = time.GetUtcNow();
            var (status, triggered) = Conditions.Apply(entry.Config, entry.Status, observation, now);
            var enabled = entry.Status.Enabled;
            if (manual && !enabled)
            {
                status = entry.Status with { Current = observation, Previous = entry.Status.Current, Checked = now, Error = null };
                triggered = false;
            }
            WatchEvent? evt = triggered
                ? new(Guid.NewGuid(), entry.Config.Id, entry.Config.Name, entry.Config.Source.Kind, "Trigger", now,
                    observation.EventSummary ?? ("Condition satisfied: " + RuleNames.Get(entry.Config.Rule.Kind)),
                    (entry.Status.Pending && entry.Status.Current?.Identity == observation.Identity ? entry.Status.Previous : entry.Status.Current)?.Text,
                    observation.Text, observation.Link, entry.Config.Priority, observation.EventTitle, observation.Tone)
                : null;
            var quick = entry.Config.Source.Kind == SourceKind.BrowserTab ||
                entry.Config.Source is { Kind: SourceKind.Screen, Mode: QuickRequest.SourceMode };
            var unchanged = entry.Status.Current?.Identity == observation.Identity && entry.Status.Current?.Text == observation.Text;
            HistoryItem? row = quick && !triggered && unchanged && entry.Status.Error is null
                ? null : History(entry, now, evt is null ? "Check" : "Trigger", evt?.Summary ?? "Check succeeded", observation.Text);
            if (evt is not null && row is not null) row = row with { Previous = evt.Previous };
            if (store.Record(entry, status, row, evt, entry.Config.Channels)) Updated?.Invoke();
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error)
        {
            var failure = SafeFailure(error);
            var now = time.GetUtcNow();
            var status = Conditions.Failure(entry.Config, entry.Status, failure, now);
            if (!entry.Status.Enabled) status = status with { State = entry.Status.State, Next = null };
            try
            {
                var row = entry.Status.Error == failure.Message ? null : History(entry, now, "Error", failure.Message, null);
                if (store.Record(entry, status, row, null, Channel.None)) Updated?.Invoke();
            }
            catch (Exception) { Faulted?.Invoke("WATCH could not save a check. It will retry."); }
            return true;
        }
        finally
        {
            running.TryRemove(entry.Config.Id, out _);
            capacity.Release();
        }
    }

    private Task<Observation> Observe(WatchConfig config, Observation? last, CancellationToken token, string? previewSecret = null) =>
        sources.TryGetValue(config.Source.Kind, out var adapter)
            ? adapter.Check(new(config, last, previewSecret), token)
            : Task.FromException<Observation>(new SourceException("This source is unavailable."));

    public static SourceException SafeFailure(Exception error) => error switch
    {
        SourceException known => known,
        OperationCanceledException => new("Check timed out."),
        HttpRequestException => new("Network request failed. Check connectivity or the endpoint."),
        UnauthorizedAccessException => new("Access to the source was denied.", true),
        IOException => new("The local source could not be read."),
        System.Text.Json.JsonException => new("The source returned invalid JSON.", unavailable: false),
        RegexMatchTimeoutException => new("The regular expression took too long.", unavailable: false),
        ArgumentException => new("Check the source configuration.", unavailable: false),
        _ => new("The check could not be completed.", unavailable: false)
    };

    private static HistoryItem History(WatchEntry entry, DateTimeOffset now, string kind, string message, string? current) =>
        new(0, entry.Config.Id, entry.Config.Name, entry.Config.Source.Kind, kind, now, message, entry.Status.Current?.Text, current);

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        if (loop is not null)
            try { await loop; }
            catch (OperationCanceledException) { }
        while (!running.IsEmpty) await Task.Delay(25);
        stop.Dispose();
    }
}

public static class RuleNames
{
    public static string Get(RuleKind kind) => kind switch
    {
        RuleKind.NotEquals => "Does not equal", RuleKind.Greater => "Greater than", RuleKind.AtLeast => "At least",
        RuleKind.Less => "Less than", RuleKind.AtMost => "At most", RuleKind.NotContains => "Does not contain",
        RuleKind.Regex => "Matches regex", RuleKind.Crossed => "Threshold crossed", RuleKind.PercentChanged => "Changed by percentage",
        _ => kind.ToString()
    };
}

