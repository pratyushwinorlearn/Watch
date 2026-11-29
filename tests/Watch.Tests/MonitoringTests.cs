using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Data.Sqlite;
using Watch.Core;
using Xunit;

namespace Watch.Tests;

public sealed class MonitoringTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("WATCH-tests-").FullName;

    [Fact]
    public async Task ChecksFileFolderLogAndTrainingData()
    {
        var files = new FileSources();
        var pdf = Path.Combine(directory, "example.pdf");
        var file = Config(SourceKind.File, pdf, "Exists");
        Assert.False((await files.Check(new(file, null), default)).Present);
        await File.WriteAllTextAsync(pdf, "test");
        Assert.True((await files.Check(new(file, null), default)).Present);
        var sub = Directory.CreateDirectory(Path.Combine(directory, "sub")).FullName;
        await File.WriteAllTextAsync(Path.Combine(sub, "second.PDF"), "example");
        var folder = Config(SourceKind.Folder, directory, "File count", "*.pdf", "recursive");
        Assert.Equal(2, (await files.Check(new(folder, null), default)).Number);
        File.Delete(pdf);
        Assert.False((await files.Check(new(file, null), default)).Present);
        Assert.Equal(1, (await files.Check(new(folder, null), default)).Number);

        var log = Path.Combine(directory, "process.log");
        await File.WriteAllTextAsync(log, "old\nloss=2.5\n");
        var logConfig = Config(SourceKind.Log, log, "Number", @"loss=([0-9.]+)");
        var first = await files.Check(new(logConfig, null), default);
        Assert.Equal(2.5, first.Number);
        await File.AppendAllTextAsync(log, "loss=1.");
        Assert.Equal(first.Identity, (await files.Check(new(logConfig, first), default)).Identity);
        await File.AppendAllTextAsync(log, "5\n");
        var next = await files.Check(new(logConfig, first), default);
        Assert.Equal(1.5, next.Number);
        Assert.NotEqual(first.Identity, next.Identity);
        await File.WriteAllTextAsync(log, """{"epoch":2,"total_epochs":8,"loss":0.4}""" + "\n");
        Assert.Equal(25, (await files.Check(new(Config(SourceKind.Training, log, "Progress"), null), default)).Number);
        Assert.Equal(.4, (await files.Check(new(Config(SourceKind.Training, log, "JSONL", "loss"), null), default)).Number);
        await File.WriteAllTextAsync(log, "epoch,name,loss\n2,\"quoted, value\",0.42\n");
        Assert.Equal(.42, (await files.Check(new(Config(SourceKind.Training, log, "CSV", "loss"), null), default)).Number);
    }

    [Fact]
    public async Task RecoversPersistedWatchAndOutboxAndRejectsStaleUpdates()
    {
        var path = Path.Combine(directory, "old.db");
        var target = Path.Combine(directory, "fixture.txt");
        var config = Config(SourceKind.File, target, "Text");
        var store = new WatchStore(path);
        store.Save(config);
        await File.WriteAllTextAsync(target, "first");
        await using (var scheduler = new Scheduler(store, [new FileSources()]))
        {
            Assert.True(await scheduler.CheckNow(config.Id));
            Assert.Equal("first", store.Get(config.Id)!.Status.Current!.Text);
        }

        var reopened = new WatchStore(path);
        var before = reopened.Get(config.Id)!;
        await File.WriteAllTextAsync(target, "second");
        await using (var scheduler = new Scheduler(reopened, [new FileSources()]))
        {
            Assert.True(await scheduler.CheckNow(config.Id));
            Assert.Equal("second", reopened.Get(config.Id)!.Status.Current!.Text);
            Assert.Single(reopened.History(config.Id, kind: "Trigger"));
            Assert.Equal(2, reopened.Due(DateTimeOffset.UtcNow.AddMinutes(1)).Count);
            Assert.False(reopened.Record(before, before.Status, null, null, Channel.None));
            reopened.Pause(config.Id, true);
            Assert.Empty(reopened.Due(DateTimeOffset.UtcNow.AddMinutes(1)));
            Assert.Equal(WatchState.Paused, reopened.Get(config.Id)!.Status.State);
            reopened.Pause(config.Id, false);
            Assert.Equal(WatchState.Active, reopened.Get(config.Id)!.Status.State);
        }
    }

    [Fact]
    public async Task PollsRealLoopbackPageChangesAndJsonValues()
    {
        await using var server = new Loopback();
        var sources = new RemoteSources(RemoteSources.Client(), new MemorySecrets());
        var website = Config(SourceKind.Website, server.Url, "Text", "#product");
        var response = server.Reply("<script>private</script><div id=product>  Out  of stock  </div>");
        var old = await sources.Check(new(website, null), default);
        await response;
        Assert.Equal("Out of stock", old.Text);
        response = server.Reply("<div id=product>In stock</div>");
        var next = await sources.Check(new(website, old), default);
        await response;
        Assert.True(Conditions.Evaluate(new(RuleKind.Changed), old, next));
        response = server.Reply("""{"node":{"values":[4,12]}}""");
        var json = await sources.Check(new(Config(SourceKind.Api, server.Url, "JSON value", "node.values.1"), null), default);
        await response;
        Assert.Equal(12, json.Number);
    }

    [Fact]
    public async Task FiltersGitHubRunAndGuardsCredentialRedirect()
    {
        var secrets = new MemorySecrets();
        secrets.Write("github", "fake-key");
        using var http = new HttpClient(new MockHttp(request =>
        {
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            Assert.Contains("status=success", request.RequestUri.Query);
            Assert.Contains("branch=main", request.RequestUri.Query);
            Assert.Equal("fake-key", request.Headers.Authorization!.Parameter);
            var payload = """{"workflow_runs":[{"id":42,"run_attempt":2,"conclusion":"success","html_url":"https://github.com/o/r/actions/runs/42"}]}""";
            return new(HttpStatusCode.OK) { Content = new StringContent(payload) };
        }));
        var git = await new RemoteSources(http, secrets).Check(new(Config(SourceKind.GitHub, "o/r", "Successful run", "build.yml", "main"), null), default);
        Assert.Equal("42/2", git.Identity);
        Assert.EndsWith("/42", git.Link);

        var watch = Config(SourceKind.Api, "https://first.example/", "JSON value", "", "X-Credential");
        secrets.Write("watch-" + watch.Id, "private");
        using var redirectHttp = new HttpClient(new MockHttp(request =>
        {
            if (request.RequestUri!.Host == "first.example")
            {
                Assert.Equal("private", request.Headers.GetValues("X-Credential").Single());
                return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new("https://second.example/") } };
            }
            Assert.False(request.Headers.Contains("X-Credential"));
            return new(HttpStatusCode.OK) { Content = new StringContent("42") };
        }));
        var api = await new RemoteSources(redirectHttp, secrets).Check(new(watch, null), default);
        Assert.Equal(42, api.Number);
    }

    [Fact]
    public async Task ReadsLocalTcpListenerAndWindowsMetrics()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var sources = new SystemSources();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
        Assert.True((await sources.Check(new(Config(SourceKind.Process, port, "Local TCP port"), null), default)).Present);
        if (OperatingSystem.IsWindows())
        {
            Assert.InRange((await sources.Check(new(Config(SourceKind.System, "This PC", "RAM usage"), null), default)).Number!.Value, 0, 100);
            Assert.InRange((await sources.Check(new(Config(SourceKind.System, "This PC", "CPU usage"), null), default)).Number!.Value, 0, 100);
        }
    }

    [Fact]
    public async Task NormalizesHtmlAndReportsInvalidOrMissingSelectors()
    {
        Assert.Equal("one two", await RemoteSources.Normalize("<div id=x>one <script>bad</script><span> two</span></div>", "#x", default));
        await Assert.ThrowsAsync<SourceException>(() => RemoteSources.Normalize("<div>one</div>", "#missing", default));
        await Assert.ThrowsAsync<SourceException>(() => RemoteSources.Normalize("<div>one</div>", "[", default));
    }

    [Fact]
    public void ImportsPausedAndStripsExternalDestinations()
    {
        var store = new WatchStore(Path.Combine(directory, "watch.db"));
        var item = Config(SourceKind.File, Path.Combine(directory, "file"), "Exists") with { Channels = Channel.Island | Channel.Ntfy };
        Assert.Equal(1, store.Import([item]));
        var entry = Assert.Single(store.List());
        Assert.NotEqual(item.Id, entry.Config.Id);
        Assert.Equal(WatchState.Paused, entry.Status.State);
        Assert.Equal(Channel.Island, entry.Config.Channels);
    }

    private static WatchConfig Config(SourceKind kind, string target, string mode, string argument = "", string extra = "") =>
        ConditionsTests.Config(new(RuleKind.Changed), new(kind, target, mode, argument, extra));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(directory, true);
    }

    private sealed class Loopback : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);

        public Loopback()
        {
            listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        }

        public string Url { get; }

        public async Task Reply(string body)
        {
            using var clock = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var client = await listener.AcceptTcpClientAsync(clock.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            while (await reader.ReadLineAsync(clock.Token) is { Length: > 0 }) { }
            var bytes = Encoding.UTF8.GetBytes(body);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), clock.Token);
            await stream.WriteAsync(bytes, clock.Token);
        }

        public ValueTask DisposeAsync() { listener.Stop(); return ValueTask.CompletedTask; }
    }
}

internal sealed class MockHttp(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(handler(request));
}

internal sealed class MemorySecrets : ISecretStore
{
    private readonly Dictionary<string, string> values = new();
    public string? Read(string key) => values.GetValueOrDefault(key);
    public void Write(string key, string value) => values[key] = value;
    public void Delete(string key) => values.Remove(key);
}

