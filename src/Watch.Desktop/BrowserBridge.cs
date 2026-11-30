using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Watch.Desktop;

internal sealed record BrowserTabTarget(Guid Session, int Id, int Window, string Browser, string Origin, string Url)
{
    public const string Mode = "Page text";

    public Source ToSource() => new(SourceKind.BrowserTab, Url, Mode, Extra: WatchStore.Encode(this));

    public static BrowserTabTarget? From(Source source)
    {
        if (source.Kind != SourceKind.BrowserTab) return null;
        try
        {
            var info = WatchStore.Decode<BrowserTabTarget>(source.Extra);
            return info.Session != Guid.Empty && info.Id >= 0 && info.Window >= 0 && info.Browser is "Chrome" or "Edge" &&
                Uri.TryCreate(info.Origin, UriKind.Absolute, out var origin) && Uri.TryCreate(info.Url, UriKind.Absolute, out var url) &&
                url.Scheme is "http" or "https" && url.UserInfo.Length == 0 &&
                origin.GetLeftPart(UriPartial.Authority) == url.GetLeftPart(UriPartial.Authority) ? info : null;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException) { return null; }
    }
}

internal sealed record BrowserTabOffer(BrowserTabTarget Target, string Title, bool Current, bool Discarded, bool Permitted, bool Focused);

internal static class NativeBrowserHost
{
    public const string Host = "com.watch.desktop";
    public const string ExtensionId = "pdfoimlecgonglkjcjgakhbibgikoiag";
    public const string Origin = "chrome-extension://" + ExtensionId + "/";
    private const string TestHost = "com.watch.desktop.test";
    public static bool Recognizes(string argument) => argument.StartsWith("chrome-extension:", StringComparison.OrdinalIgnoreCase);
    public static async Task<int> OpenNotification(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "watch-open" || uri.Host != "source" ||
            !Guid.TryParseExact(uri.AbsolutePath.Trim('/'), "D", out var id) || id == Guid.Empty) return 2;
        using var pipe = new NamedPipeClientStream(".", PipeName(), PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await pipe.ConnectAsync(timeout.Token);
            await BrowserFrames.Write(pipe, Encoding.UTF8.GetBytes(WatchStore.Encode(new { type = "open-source", watch = id })), timeout.Token);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { return 1; }
    }
    public static string PipeName(bool isolated = false)
    {
        using var user = WindowsIdentity.GetCurrent();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.User?.Value ?? Environment.UserName)))[..20];
        return "watch-browser-" + key + (isolated ? "-test" : "");
    }

    public static void Register(string directory, bool isolated = false)
    {
        if (Environment.ProcessPath is not { } executable) throw new InvalidOperationException();
        var host = isolated ? TestHost : Host;
        var path = Path.Combine(directory, host + ".json");
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, WatchStore.Encode(new
        {
            name = host,
            description = "WATCH browser connection",
            path = executable,
            type = "stdio",
            allowed_origins = new[] { Origin }
        }));
        foreach (var key in RegistryKeys(host))
            using (var registry = Registry.CurrentUser.CreateSubKey(key))
                registry.SetValue("", path, RegistryValueKind.String);
    }

    public static void Unregister(string directory, bool isolated = false)
    {
        var host = isolated ? TestHost : Host;
        var path = Path.Combine(directory, host + ".json");
        foreach (var key in RegistryKeys(host))
        {
            using var registry = Registry.CurrentUser.OpenSubKey(key, writable: true);
            if (registry?.GetValue("") is string current && current.Equals(path, StringComparison.OrdinalIgnoreCase))
                registry.DeleteValue("", false);
        }
    }

    private static string[] RegistryKeys(string host) =>
        [@"SOFTWARE\Google\Chrome\NativeMessagingHosts\" + host, @"SOFTWARE\Microsoft\Edge\NativeMessagingHosts\" + host];

    public static async Task<int> Run(string[] args)
    {
        if (args.Length == 0 || args[0] != Origin) return 2;
        var isolated = Environment.GetEnvironmentVariable("WATCH_BROWSER_TEST") == "1";
        using var pipe = new NamedPipeClientStream(".", PipeName(isolated), PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            using var connect = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await pipe.ConnectAsync(connect.Token);
            return await Relay(pipe);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException) { return 1; }
    }

    private static async Task<int> Relay(NamedPipeClientStream pipe)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        using var stop = new CancellationTokenSource();
        var inbound = Forward(input, pipe, stop.Token);
        var outbound = Forward(pipe, output, stop.Token);
        await Task.WhenAny(inbound, outbound);
        await stop.CancelAsync();
        return 0;
    }

    private static async Task Forward(Stream from, Stream to, CancellationToken token)
    {
        try
        {
            while (await BrowserFrames.Read(from, token) is { } frame)
                await BrowserFrames.Write(to, frame, token);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException) { }
    }
}

internal static class BrowserFrames
{
    private const int MaxBytes = 512 * 1024;
    public static async Task<byte[]?> Read(Stream stream, CancellationToken token)
    {
        var prefix = new byte[4];
        if (await stream.ReadAsync(prefix.AsMemory(0, 1), token) == 0) return null;
        await stream.ReadExactlyAsync(prefix.AsMemory(1), token);
        var count = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (count <= 0 || count > MaxBytes) throw new InvalidDataException("WATCH browser frame size is invalid.");
        var body = new byte[count];
        await stream.ReadExactlyAsync(body, token);
        return body;
    }

    public static async Task Write(Stream stream, byte[] data, CancellationToken token)
    {
        if (data.Length is <= 0 or > MaxBytes) throw new InvalidDataException("WATCH browser frame size is invalid.");
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, data.Length);
        await stream.WriteAsync(prefix, token);
        await stream.WriteAsync(data, token);
        await stream.FlushAsync(token);
    }
}

internal sealed class BrowserBridge(bool isolated = false) : ISourceAdapter, IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<Guid, BrowserConnection> connections = new();
    private readonly ConcurrentDictionary<int, Task> workers = new();
    private Task? listener;
    public event Action? Changed;
    public event Action<Guid>? OpenRequested;
    public IReadOnlyCollection<SourceKind> Kinds { get; } = [SourceKind.BrowserTab];
    public int Connected => connections.Count;

    public void Start() => listener ??= Task.Run(Listen);

    private async Task Listen()
    {
        var number = 0;
        while (!lifetime.IsCancellationRequested)
        {
            NamedPipeServerStream? stream = null;
            try
            {
                stream = new NamedPipeServerStream(NativeBrowserHost.PipeName(isolated), PipeDirection.InOut, 12,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await stream.WaitForConnectionAsync(lifetime.Token);
                var id = ++number;
                var worker = Handle(stream);
                workers.TryAdd(id, worker);
                _ = worker.ContinueWith(completed =>
                {
                    workers.TryRemove(id, out var _);
                }, TaskScheduler.Default);
                stream = null;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { break; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(1000, lifetime.Token);
            }
            finally { stream?.Dispose(); }
        }
    }

    private async Task Handle(NamedPipeServerStream stream)
    {
        using (stream)
        {
            BrowserConnection? connection = null;
            try
            {
                using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                helloTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                var bytes = await BrowserFrames.Read(stream, helloTimeout.Token);
                if (bytes is null) return;
                using var hello = JsonDocument.Parse(bytes);
                var data = hello.RootElement;
                if (String(data, "type") == "open-source" && Guid.TryParse(String(data, "watch"), out var watchId) && watchId != Guid.Empty)
                {
                    OpenRequested?.Invoke(watchId);
                    return;
                }
                if (String(data, "type") != "hello" || Integer(data, "version") != 1 ||
                    !Guid.TryParse(String(data, "session"), out var session) || session == Guid.Empty ||
                    String(data, "browser") is not ("Chrome" or "Edge")) return;
                connection = new BrowserConnection(session, String(data, "browser")!, stream);
                await BrowserFrames.Write(stream, """{"type":"ready"}"""u8.ToArray(), helloTimeout.Token);
                if (!connections.TryAdd(session, connection)) return;
                Changed?.Invoke();
                await connection.Receive(lifetime.Token);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or OperationCanceledException or JsonException) { }
            finally
            {
                if (connection is not null && connections.TryRemove(new KeyValuePair<Guid, BrowserConnection>(connection.Session, connection)))
                    Changed?.Invoke();
                connection?.Disconnect();
            }
        }
    }

    public async Task<IReadOnlyList<BrowserTabOffer>> Tabs(CancellationToken token)
    {
        var requests = connections.Values.Select(async client =>
        {
            try
            {
                var response = await client.Request("list", null, token);
                if (!response.TryGetProperty("tabs", out var array) || array.ValueKind != JsonValueKind.Array) return [];
                return array.EnumerateArray().Take(250).Select(tab => Offer(client, tab)).OfType<BrowserTabOffer>().ToArray();
            }
            catch (SourceException) { return []; }
        });
        return (await Task.WhenAll(requests)).SelectMany(items => items).ToArray();
    }

    private static BrowserTabOffer? Offer(BrowserConnection client, JsonElement tab)
    {
        if (tab.ValueKind != JsonValueKind.Object) return null;
        var urlText = String(tab, "url");
        var id = Integer(tab, "id");
        var browserWindow = Integer(tab, "window");
        if (id < 0 || browserWindow < 0 || urlText is null || urlText.Length > 1900 ||
            !Uri.TryCreate(urlText, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0) return null;
        var url = SourceSafety.PublicHttpLink(uri);
        var title = SourceSafety.Clip(String(tab, "title")?.Trim() ?? "", 100);
        return new(new(client.Session, id, browserWindow, client.Browser, uri.GetLeftPart(UriPartial.Authority), url),
            title.Length == 0 ? uri.Host : title, Flag(tab, "current"), Flag(tab, "discarded"), Flag(tab, "permitted"), Flag(tab, "focused"));
    }

    public async Task<Observation> Check(CheckContext context, CancellationToken token)
    {
        var selected = BrowserTabTarget.From(context.Config.Source) ?? throw new SourceException("Select this tab again.", unavailable: false);
        var response = await Client(selected).Request("read", selected, token);
        var status = String(response, "status");
        if (status != "ok") throw new SourceException(status switch
        {
            "closed" => "Tab closed. Select it again if you reopen it.",
            "suspended" => "Tab suspended. It will be checked when the browser reloads it.",
            "permission" => "Allow this site in the WATCH browser extension.",
            "navigated" => "Tab moved to another site. Return to the original site to continue.",
            "loading" => "Waiting for this page to finish loading.",
            _ => "The browser could not read this tab."
        });
        var value = String(response, "text");
        if (value is null) throw new SourceException("The browser returned no readable text.");
        var prior = context.Previous;
        var link = String(response, "url");
        var safeLink = Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 &&
            uri.GetLeftPart(UriPartial.Authority) == selected.Origin ? SourceSafety.PublicHttpLink(uri) : selected.Url;
        var observation = QuickChanges.Read(new(QuickIntent.Meaningful), new("Browser tab text", SourceSafety.Clip(value, 10000)), prior, false);
        return observation with
        {
            Link = safeLink, EventTitle = "Page changed",
            EventSummary = "The watched tab contains updated text."
        };
    }

    public async Task<bool> Open(BrowserTabTarget selected, CancellationToken token)
    {
        try { return String(await Client(selected).Request("open", selected, token), "status") == "ok"; }
        catch (SourceException) { return false; }
    }

    private BrowserConnection Client(BrowserTabTarget selected) =>
        connections.TryGetValue(selected.Session, out var connection) ? connection :
        throw new SourceException(Connected == 0 ? "Connect the WATCH browser extension to continue."
            : "The original browser session ended. Select the tab again.");

    internal static string? String(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    internal static int Integer(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number) ? number : -1;
    private static bool Flag(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.True;

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        if (listener is not null)
            try { await listener; } catch (OperationCanceledException) { }
        await Task.WhenAll(workers.Values.ToArray());
        lifetime.Dispose();
    }

    private sealed class BrowserConnection(Guid session, string browser, NamedPipeServerStream stream)
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> pending = new();
        private readonly SemaphoreSlim outgoing = new(1);
        private volatile bool disconnected;
        public Guid Session { get; } = session;
        public string Browser { get; } = browser;

        public async Task<JsonElement> Request(string verb, BrowserTabTarget? target, CancellationToken token)
        {
            if (disconnected) throw new SourceException("The browser disconnected.");
            var request = Guid.NewGuid().ToString("N");
            var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.TryAdd(request, reply);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await outgoing.WaitAsync(deadline.Token);
                try
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { type = verb, request,
                        tab = target?.Id, origin = target?.Origin, session = Session }, WatchStore.Json);
                    await BrowserFrames.Write(stream, bytes, deadline.Token);
                }
                finally { outgoing.Release(); }
                return await reply.Task.WaitAsync(deadline.Token);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or OperationCanceledException or ObjectDisposedException)
            {
                throw new SourceException("The browser did not answer. WATCH will retry.");
            }
            finally { pending.TryRemove(request, out _); }
        }

        public async Task Receive(CancellationToken token)
        {
            while (await BrowserFrames.Read(stream, token) is { } bytes)
            {
                using var response = JsonDocument.Parse(bytes);
                var message = response.RootElement;
                if (String(message, "type") == "result" && String(message, "request") is { } request &&
                    pending.TryRemove(request, out var reply))
                    reply.TrySetResult(message.Clone());
            }
        }

        public void Disconnect()
        {
            disconnected = true;
            foreach (var (_, reply) in pending) reply.TrySetException(new SourceException("The browser disconnected."));
        }
    }
}
