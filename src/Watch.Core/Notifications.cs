using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Watch.Core;

public sealed record NotificationSettings(
    Channel Enabled = Channel.Island | Channel.Windows | Channel.Sound,
    bool DoNotDisturb = false, bool QuietHours = false, int QuietStart = 22, int QuietEnd = 7,
    string NtfyServer = "https://ntfy.sh", string NtfyTopic = "", string TelegramChat = "",
    bool ShareNames = false, bool ShareValues = false, bool ShareLink = false, int IslandSeconds = 7, bool PhoneAlerts = true)
{
    public bool IsQuiet(DateTimeOffset local)
    {
        var hour = local.Hour;
        return DoNotDisturb || (QuietHours && (QuietStart < QuietEnd
            ? hour >= QuietStart && hour < QuietEnd : hour >= QuietStart || hour < QuietEnd));
    }

    public bool Allows(Channel channel, DateTimeOffset local) => Enabled.HasFlag(channel) && !IsQuiet(local) &&
        (PhoneAlerts || channel is not (Channel.Ntfy or Channel.Telegram));

    public Channel WatchChannels() => Channel.Island | Channel.Windows | (Enabled & Channel.Sound) |
        (PhoneAlerts ? Enabled & (Channel.Ntfy | Channel.Telegram) : Channel.None);
}

public interface IDesktopNotifications
{
    Task<string> Send(Channel channel, WatchEvent evt, CancellationToken token);
}

public sealed class NotificationDispatcher(WatchStore store, HttpClient http, ISecretStore secrets,
    IDesktopNotifications desktop, Func<NotificationSettings> settings) : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private Task? loop;
    public event Action? Updated;

    public void Start() => loop ??= Task.Run(Run);

    private async Task Run()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            try
            {
                await Parallel.ForEachAsync(store.Due(DateTimeOffset.UtcNow),
                    new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop.Token },
                    async (delivery, token) => await Deliver(delivery, token));
            }
            catch (Exception error) when (error is not OperationCanceledException) { }
        } while (await timer.WaitForNextTickAsync(stop.Token));
    }

    private async Task Deliver(Delivery delivery, CancellationToken token)
    {
        if (!store.IsPending(delivery)) return;
        var preferences = settings();
        var now = DateTimeOffset.Now;
        if (!preferences.Allows(delivery.Channel, now))
        {
            store.DeliveryResult(delivery, now, "Suppressed by notification preferences.", false);
            Updated?.Invoke();
            return;
        }
        try
        {
            var status = await Send(delivery.Channel, delivery.Event, preferences, token);
            store.DeliveryResult(delivery, now, status, true);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            var failure = Scheduler.SafeFailure(error);
            var transient = !failure.Authentication && (failure.Unavailable || failure.RetryAfter.HasValue);
            var retry = transient && delivery.Attempts < 8 &&
                delivery.Channel is Channel.Ntfy or Channel.Telegram
                ? now + RetryDelay(delivery.Attempts, failure.RetryAfter) : (DateTimeOffset?)null;
            store.DeliveryResult(delivery, now, failure.Message + (retry.HasValue ? " Will retry." : ""), false, retry);
        }
        Updated?.Invoke();
    }

    public static TimeSpan RetryDelay(int attempts, TimeSpan? server) =>
        TimeSpan.FromSeconds(Math.Max(Math.Min(900, 10 * Math.Pow(2, Math.Clamp(attempts, 0, 10))), server?.TotalSeconds ?? 0));

    public async Task<string> Test(Channel channel, NotificationSettings preferences, CancellationToken token = default)
    {
        if (!preferences.Enabled.HasFlag(channel))
            throw new SourceException("Enable this destination before sending a test.", unavailable: false);
        var evt = new WatchEvent(Guid.NewGuid(), Guid.Empty, "WATCH test", SourceKind.File, "Test",
            DateTimeOffset.UtcNow, "This is a test notification from WATCH.", null, null, null, Priority.Normal);
        return await Send(channel, evt, preferences, token);
    }

    private async Task<string> Send(Channel channel, WatchEvent evt, NotificationSettings preferences, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        token = timeout.Token;
        if (channel is not (Channel.Ntfy or Channel.Telegram))
            return await desktop.Send(channel, evt, token);

        var title = preferences.ShareNames || evt.Kind == "Test" ? SourceSafety.PublicValue(evt.Name) : "WATCH";
        var text = evt.Kind == "Test" ? evt.Summary : SourceSafety.PublicValue(evt.Title ?? "Watch changed");
        text += "\n" + evt.Time.ToLocalTime().ToString("g");
        if (preferences.ShareValues && evt.Current is not null)
            text += "\n" + SourceSafety.PublicValue(evt.Previous) + " → " + SourceSafety.PublicValue(evt.Current);
        string? link = null;
        if (preferences.ShareLink && Uri.TryCreate(evt.Link, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0)
            link = SourceSafety.PublicHttpLink(uri);

        if (channel == Channel.Ntfy)
        {
            var server = SourceSafety.HttpUri(preferences.NtfyServer, true);
            if (server.Query.Length > 0 || server.Fragment.Length > 0 ||
                !Conditions.Pattern(@"^[A-Za-z0-9_-]{1,64}\z").IsMatch(preferences.NtfyTopic))
                throw new SourceException("Configure a valid ntfy server and topic.", unavailable: false);
            var secret = secrets.Read("ntfy");
            if (string.IsNullOrWhiteSpace(secret)) throw new SourceException("An ntfy access token is required.", true);
            using var request = new HttpRequestMessage(HttpMethod.Post, server)
            {
                Content = JsonContent.Create(new
                {
                    topic = preferences.NtfyTopic, title, message = text,
                    priority = evt.Priority == Priority.Critical ? 5 : evt.Priority == Priority.High ? 4 : 3, click = link
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            RemoteSources.EnsureSuccess(response);
            return "ntfy accepted the publish request.";
        }

        var tokenText = secrets.Read("telegram");
        var chatId = secrets.Read("telegram-chat");
        if (tokenText is null || !Conditions.Pattern(@"^[0-9]+:[A-Za-z0-9_-]+\z").IsMatch(tokenText))
            throw new SourceException("Add a valid Telegram bot token.", authentication: true);
        if (!long.TryParse(chatId, out var chat))
            throw new SourceException("Enter a numeric Telegram chat ID.", unavailable: false);
        using var telegram = new HttpRequestMessage(HttpMethod.Post, $"https://api.telegram.org/bot{tokenText}/sendMessage")
        {
            Content = JsonContent.Create(new { chat_id = chat, text = title + "\n" + text + (link is null ? "" : "\n" + link),
                link_preview_options = new { is_disabled = true } })
        };
        using var result = await http.SendAsync(telegram, HttpCompletionOption.ResponseHeadersRead, token);
        using var body = JsonDocument.Parse(await RemoteSources.ReadBounded(result, token));
        if ((int)result.StatusCode == 429 && body.RootElement.TryGetProperty("parameters", out var parameters)
            && parameters.TryGetProperty("retry_after", out var wait) && wait.TryGetInt32(out var seconds))
            throw new SourceException("Telegram is rate limiting requests.", retryAfter: TimeSpan.FromSeconds(Math.Max(0, seconds)));
        RemoteSources.EnsureSuccess(result);
        if (!body.RootElement.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new SourceException("Telegram rejected the message.", unavailable: false);
        return "Telegram accepted the message.";
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        if (loop is not null)
            try { await loop; }
            catch (OperationCanceledException) { }
        stop.Dispose();
    }
}

