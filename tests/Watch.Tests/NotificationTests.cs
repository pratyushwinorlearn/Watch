using System.Net;
using Watch.Core;
using Xunit;

namespace Watch.Tests;

public sealed class NotificationTests
{
    [Fact]
    public async Task NtfyAndTelegramUseDocumentedRoutesAndReportProviderAcceptance()
    {
        var secrets = new MemorySecrets();
        secrets.Write("ntfy", "ntfy-fixture");
        secrets.Write("telegram", "123:telegram-fixture");
        secrets.Write("telegram-chat", "1234");
        var posts = 0;
        using var client = new HttpClient(new MockHttp(request =>
        {
            var posted = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Contains("test notification from WATCH", posted);
            posts++;
            if (request.RequestUri!.Host == "localhost")
            {
                Assert.Contains("private-topic", posted);
                Assert.Equal("ntfy-fixture", request.Headers.Authorization!.Parameter);
                return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
            }
            Assert.Equal("api.telegram.org", request.RequestUri.Host);
            Assert.EndsWith("/sendMessage", request.RequestUri.AbsolutePath);
            Assert.Contains("1234", posted);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""") };
        }));
        using var temp = new DatabaseFixture();
        await using var dispatcher = new NotificationDispatcher(temp.Store, client, secrets, new LocalNotification(), () => new());
        var settings = new NotificationSettings(Channel.Ntfy | Channel.Telegram, NtfyServer: "http://localhost:6984", NtfyTopic: "private-topic");
        Assert.Contains("accepted", await dispatcher.Test(Channel.Ntfy, settings));
        Assert.Contains("accepted", await dispatcher.Test(Channel.Telegram, settings));
        Assert.Equal(2, posts);
        await Assert.ThrowsAsync<SourceException>(() => dispatcher.Test(Channel.Sound, settings));
    }

    [Fact]
    public async Task DrainsPersistentQueueAndRecordsDesktopDelivery()
    {
        using var temp = new DatabaseFixture();
        var watch = ConditionsTests.Config(new(RuleKind.Changed)) with { Channels = Channel.Island };
        temp.Store.Save(watch);
        var entry = temp.Store.Get(watch.Id)!;
        var now = DateTimeOffset.UtcNow;
        var evt = new WatchEvent(Guid.NewGuid(), watch.Id, watch.Name, SourceKind.File, "Trigger", now,
            "Changed", "previous", "current", null, Priority.Normal);
        Assert.True(temp.Store.Record(entry, entry.Status, null, evt, watch.Channels));
        using var client = new HttpClient(new MockHttp(_ => throw new InvalidOperationException("unexpected HTTP request")));
        var desktop = new LocalNotification();
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var dispatcher = new NotificationDispatcher(temp.Store, client, new MemorySecrets(), desktop, () => new());
        dispatcher.Updated += () => signal.TrySetResult();
        dispatcher.Start();
        await signal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, desktop.Total);
        Assert.Single(temp.Store.History(watch.Id, kind: "Delivered"));
        Assert.Empty(temp.Store.Due(now.AddMinutes(1)));
    }

    [Fact]
    public void QuietHoursAndRetryPolicies()
    {
        var settings = new NotificationSettings(QuietHours: true, QuietStart: 22, QuietEnd: 7);
        var night = new DateTimeOffset(2026, 1, 1, 23, 0, 0, TimeSpan.Zero);
        Assert.True(settings.IsQuiet(night));
        Assert.True(settings.IsQuiet(night.AddHours(6)));
        Assert.False(settings.IsQuiet(night.AddHours(10)));
        Assert.Equal(TimeSpan.FromSeconds(40), NotificationDispatcher.RetryDelay(2, null));
        Assert.Equal(TimeSpan.FromMinutes(2), NotificationDispatcher.RetryDelay(0, TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task AiDraftIgnoresUntrustedExtraFieldsAndRequiresExplicitSave()
    {
        var secrets = new MemorySecrets();
        secrets.Write("ai", "mock-api-secret");
        using var client = new HttpClient(new MockHttp(request =>
        {
            Assert.Equal("localhost", request.RequestUri!.Host);
            Assert.Equal("mock-api-secret", request.Headers.Authorization!.Parameter);
            var content = """{"name":"File update","sourceKind":"File","target":"","mode":"Text","ruleKind":"Changed","channels":"Telegram","command":"ignored"}""";
            return new(HttpStatusCode.OK) { Content = new StringContent(WatchStore.Encode(new { choices = new[] { new { message = new { content } } } })) };
        }));
        var ai = new OpenAiCompatibleProvider(client, secrets);
        var draft = await ai.Draft("Tell me when a file changes.", new AiSettings(true, Model: "fixture"), default);
        Assert.Equal(SourceKind.File, draft.Source.Kind);
        Assert.Equal(Channel.Island | Channel.Windows, draft.Channels);
        Assert.Throws<ArgumentException>(() => draft.Validate());
    }

    private sealed class LocalNotification : IDesktopNotifications
    {
        public int Total { get; private set; }
        public Task<string> Send(Channel channel, WatchEvent evt, CancellationToken token)
        {
            Total++;
            return Task.FromResult("Displayed locally.");
        }
    }

    private sealed class DatabaseFixture : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("WATCH-notifications-");
        public WatchStore Store { get; }
        public DatabaseFixture() => Store = new WatchStore(Path.Combine(folder.FullName, "watch.db"));
        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}

