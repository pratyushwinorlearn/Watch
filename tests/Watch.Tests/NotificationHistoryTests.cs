using Watch.Core;
using Xunit;

namespace Watch.Tests;

public sealed class NotificationHistoryTests
{
    [Fact]
    public void PersistsDetectionTimeAndCorrelatesDeliveryWithoutRecreatingAClearedEntry()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var filename = Path.Combine(directory.FullName, "watch.db");
            var store = new WatchStore(filename);
            var config = new WatchConfig(Guid.NewGuid(), "Page A", new(SourceKind.Website, "https://example.com", "Text"),
                new(RuleKind.Changed));
            store.SaveNew([config]);
            var entry = store.Get(config.Id)!;
            var detected = new DateTimeOffset(2026, 11, 30, 4, 18, 9, TimeSpan.FromHours(5.5));
            var notification = new WatchEvent(Guid.NewGuid(), config.Id, config.Name, config.Source.Kind, "Trigger",
                detected, "Selected page text changed.", "Waiting", "Published", config.Source.Target, Priority.Normal,
                "Page changed", EventTone.Neutral);
            Assert.True(store.Record(entry, entry.Status, null, notification, Channel.Island | Channel.Ntfy));
            var due = store.Due(detected).ToDictionary(item => item.Channel);
            store.DeliveryResult(due[Channel.Island], detected.AddSeconds(2), "Queued for the island.", true);
            var reopened = new WatchStore(filename);
            var snapshot = Assert.Single(reopened.Notifications());
            Assert.Equal(detected, snapshot.Event.Time);
            Assert.Equal(Channel.Ntfy, snapshot.Pending);
            Assert.Equal(notification.Id, Assert.Single(snapshot.Deliveries).EventId);
            reopened.ClearNotification(snapshot.Event);
            reopened.DeliveryResult(due[Channel.Ntfy], detected.AddSeconds(5), "Accepted.", true);
            Assert.Empty(reopened.Notifications());
            Assert.Empty(reopened.History(config.Id));
            Assert.NotNull(reopened.Get(config.Id));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(Channel.Ntfy, true, Channel.Ntfy)]
    [InlineData(Channel.Telegram, true, Channel.Telegram)]
    [InlineData(Channel.Ntfy | Channel.Sound, false, Channel.Sound)]
    [InlineData(Channel.None, true, Channel.None)]
    public void NewWatchesInheritEnabledPhoneAndSoundPreferences(Channel configured, bool phone, Channel expected)
    {
        var preferences = new NotificationSettings(Enabled: configured, PhoneAlerts: phone);
        Assert.Equal(Channel.Island | Channel.Windows | expected, preferences.WatchChannels());
    }
}
