using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Watch.Core;

public sealed class WatchStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
        MaxDepth = 24
    };

    private readonly string connectionString;
    private readonly object gate = new();

    public WatchStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString();
        lock (gate)
        {
            using var db = Open();
            using var version = Command(db, null, "PRAGMA user_version");
            var number = Convert.ToInt32(version.ExecuteScalar());
            if (number > 1) throw new InvalidDataException("This WATCH database needs a newer version.");
            if (number == 1)
            {
                Execute(db, null, "CREATE INDEX IF NOT EXISTS history_event ON history(json_extract(row,'$.eventId'))");
                return;
            }
            Execute(db, null, "PRAGMA journal_mode=WAL");
            using var transaction = db.BeginTransaction();
            Execute(db, transaction, """
                CREATE TABLE watches(id TEXT PRIMARY KEY, config TEXT NOT NULL, status TEXT NOT NULL, version INTEGER NOT NULL);
                CREATE TABLE history(id INTEGER PRIMARY KEY, watch TEXT NOT NULL, time INTEGER NOT NULL, row TEXT NOT NULL);
                CREATE INDEX history_watch ON history(watch,id DESC);
                CREATE INDEX history_time ON history(time);
                CREATE INDEX history_event ON history(json_extract(row,'$.eventId'));
                CREATE TABLE outbox(event TEXT NOT NULL, channel INTEGER NOT NULL, due INTEGER NOT NULL, row TEXT NOT NULL, PRIMARY KEY(event,channel));
                CREATE INDEX outbox_due ON outbox(due);
                CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
                PRAGMA user_version=1;
                """);
            transaction.Commit();
        }
    }

    public IReadOnlyList<WatchEntry> List() => Read(db =>
    {
        using var command = Command(db, null, "SELECT config,status FROM watches");
        using var rows = command.ExecuteReader();
        var result = new List<WatchEntry>();
        while (rows.Read()) result.Add(Entry(rows));
        return result;
    });

    public WatchEntry? Get(Guid id) => Read(db => Get(db, null, id));

    public void SaveNew(IEnumerable<WatchConfig> configurations)
    {
        var items = configurations.Select(config => config.Validate()).ToArray();
        Write((db, tx) =>
        {
            foreach (var config in items)
                Save(db, tx, config, new WatchStatus(Version: 1));
        });
    }

    public void Save(WatchConfig config, Observation? baseline = null)
    {
        config.Validate();
        Write((db, tx) =>
        {
            var previous = Get(db, tx, config.Id);
            var status = previous?.Status ?? new WatchStatus();
            if (previous is null && baseline is not null)
                status = Conditions.Apply(config, status, baseline, DateTimeOffset.UtcNow).Status;
            if (previous is not null && (previous.Config.Source != config.Source || previous.Config.Rule != config.Rule))
                status = new WatchStatus(status.State == WatchState.Paused ? WatchState.Paused : WatchState.Active,
                    Version: status.Version);
            Save(db, tx, config, status with { Version = status.Version + 1, Next = baseline is null ? null : status.Next });
        });
    }

    public int Import(IEnumerable<WatchConfig> items)
    {
        var imported = items.Take(501).Select(config => (config with { Id = Guid.NewGuid(), Created = DateTimeOffset.UtcNow,
            Channels = config.Channels & (Channel.Island | Channel.Windows | Channel.Sound) }).Validate()).ToArray();
        if (imported.Length > 500) throw new ArgumentException("Import up to 500 watches at a time.");
        Write((db, tx) =>
        {
            foreach (var config in imported)
                Save(db, tx, config, new WatchStatus(WatchState.Paused, Version: 1));
        });
        return imported.Length;
    }

    public void Pause(Guid id, bool paused) => Write((db, tx) =>
    {
        var entry = Get(db, tx, id);
        if (entry is not null)
            SetPaused(db, tx, entry, paused);
    });

    public void PauseAll(bool paused) => Write((db, tx) =>
    {
        using var command = Command(db, tx, "SELECT config,status FROM watches");
        var entries = new List<WatchEntry>();
        using (var rows = command.ExecuteReader())
            while (rows.Read()) entries.Add(Entry(rows));
        foreach (var entry in entries)
            if (paused ? entry.Status.Enabled : entry.Status.State == WatchState.Paused)
                SetPaused(db, tx, entry, paused);
    });

    public void Stop(Guid? id = null) => Write((db, tx) =>
    {
        using var command = Command(db, tx, "SELECT config,status FROM watches WHERE $id IS NULL OR id=$id",
            ("$id", id?.ToString()));
        var entries = new List<WatchEntry>();
        using (var rows = command.ExecuteReader())
            while (rows.Read()) entries.Add(Entry(rows));
        foreach (var entry in entries.Where(entry => entry.Status.Enabled || entry.Status.State == WatchState.Paused))
        {
            Save(db, tx, entry.Config, entry.Status with
            {
                State = WatchState.Stopped, Next = null, Version = entry.Status.Version + 1,
                Pending = false, Matches = 0, MatchedSince = null
            });
            CancelDeliveries(db, tx, entry.Config.Id);
        }
    });

    private static void SetPaused(SqliteConnection db, SqliteTransaction tx, WatchEntry entry, bool paused)
    {
        var status = entry.Status with
        {
            State = paused ? WatchState.Paused : WatchState.Active, Next = null, Version = entry.Status.Version + 1,
            Pending = false, Matches = 0, MatchedSince = null
        };
        Save(db, tx, entry.Config, status);
        if (paused) CancelDeliveries(db, tx, entry.Config.Id);
    }

    public void Delete(Guid id) => Write((db, tx) =>
    {
        Execute(db, tx, "DELETE FROM watches WHERE id=$id", ("$id", id.ToString()));
        CancelDeliveries(db, tx, id);
    });

    private static void CancelDeliveries(SqliteConnection db, SqliteTransaction tx, Guid id) =>
        Execute(db, tx, "DELETE FROM outbox WHERE json_extract(row,'$.event.watchId')=$id", ("$id", id.ToString()));

    public bool Record(WatchEntry expected, WatchStatus status, HistoryItem? history, WatchEvent? evt, Channel channels)
    {
        var changed = false;
        Write((db, tx) =>
        {
            var update = status with { Version = expected.Status.Version + 1 };
            using var command = Command(db, tx, "UPDATE watches SET status=$s,version=$v WHERE id=$id AND version=$old",
                ("$s", Encode(update)), ("$v", update.Version), ("$id", expected.Config.Id.ToString()), ("$old", expected.Status.Version));
            if (command.ExecuteNonQuery() == 0) return;
            changed = true;
            if (history is not null && history.Kind != "Trigger") AddHistory(db, tx, history);
            if (evt is null)
            {
                if (history?.Kind == "Trigger") AddHistory(db, tx, history);
                return;
            }
            AddHistory(db, tx, new(0, evt.WatchId, evt.Name, evt.Source, "Trigger", evt.Time, evt.Summary, evt.Previous, evt.Current,
                EventId: evt.Id, Title: evt.Title, Tone: evt.Tone, Link: evt.Link, Destinations: channels));
            foreach (var channel in Enum.GetValues<Channel>().Where(channel => channel != Channel.None && channels.HasFlag(channel)))
            {
                var delivery = new Delivery(evt.Id, channel, evt, 0, evt.Time);
                Execute(db, tx, "INSERT INTO outbox(event,channel,due,row) VALUES($e,$c,$d,$r)",
                    ("$e", evt.Id.ToString()), ("$c", (int)channel), ("$d", Unix(evt.Time)), ("$r", Encode(delivery)));
            }
        });
        return changed;
    }

    public IReadOnlyList<HistoryItem> History(Guid? watch = null, int limit = 1000,
        DateTimeOffset? since = null, string? kind = null, SourceKind? source = null, Channel? channel = null) => Read(db =>
    {
        const string sql = """
            SELECT id,row FROM history WHERE ($watch IS NULL OR watch=$watch)
            AND ($since IS NULL OR time >= $since)
            AND ($kind IS NULL OR json_extract(row,'$.kind')=$kind)
            AND ($source IS NULL OR json_extract(row,'$.source')=$source)
            AND ($channel IS NULL OR json_extract(row,'$.channel')=$channel)
            ORDER BY id DESC LIMIT $limit
            """;
        using var command = Command(db, null, sql,
            ("$watch", watch?.ToString()), ("$since", since?.ToUnixTimeMilliseconds()), ("$kind", kind),
            ("$source", source?.ToString()), ("$channel", channel?.ToString()), ("$limit", Math.Clamp(limit, 1, 100000)));
        return ReadHistory(command);
    });

    private static List<HistoryItem> ReadHistory(SqliteCommand command)
    {
        using var rows = command.ExecuteReader();
        var result = new List<HistoryItem>();
        while (rows.Read()) result.Add(Decode<HistoryItem>(rows.GetString(1)) with { Id = rows.GetInt64(0) });
        return result;
    }

    public int CountHistory(string kind, DateTimeOffset since) => Read(db =>
    {
        using var command = Command(db, null, "SELECT count(*) FROM history WHERE time >= $time AND json_extract(row,'$.kind')=$kind",
            ("$time", Unix(since)), ("$kind", kind));
        return Convert.ToInt32(command.ExecuteScalar());
    });

    public void ClearHistory() => Write((db, tx) => Execute(db, tx, "DELETE FROM history"));

    public IReadOnlyList<NotificationRecord> Notifications(int limit = 50) => Read(db =>
    {
        using var events = Command(db, null, """
            SELECT id,row FROM history WHERE json_extract(row,'$.kind')='Trigger' ORDER BY time DESC,id DESC LIMIT $limit
            """, ("$limit", Math.Clamp(limit, 1, 500)));
        var history = ReadHistory(events);
        var ids = Encode(history.Select(record => record.EventId).OfType<Guid>().ToArray());
        using var deliveries = Command(db, null, """
            SELECT id,row FROM history
            WHERE json_extract(row,'$.eventId') IN (SELECT value FROM json_each($ids))
              AND json_extract(row,'$.kind') IN ('Delivered','Delivery failed')
            ORDER BY id DESC
            """, ("$ids", ids));
        var attempts = ReadHistory(deliveries).ToLookup(row => row.EventId);
        using var pending = Command(db, null, "SELECT event,channel FROM outbox WHERE event IN (SELECT value FROM json_each($ids))", ("$ids", ids));
        var masks = new Dictionary<Guid, Channel>();
        using (var queued = pending.ExecuteReader())
            while (queued.Read())
            {
                var id = Guid.Parse(queued.GetString(0));
                masks[id] = masks.GetValueOrDefault(id) | (Channel)queued.GetInt32(1);
            }
        return history.Select(item =>
        {
            if (item.EventId is null) return new NotificationRecord(item, []);
            return new NotificationRecord(item, attempts[item.EventId].DistinctBy(row => row.Channel).ToArray(),
                masks.GetValueOrDefault(item.EventId.Value));
        }).ToArray();
    });

    public void ClearNotification(HistoryItem item) => Write((db, tx) =>
    {
        if (item.EventId is { } eventId)
            Execute(db, tx, "DELETE FROM history WHERE watch=$watch AND json_extract(row,'$.eventId')=$event",
                ("$watch", item.WatchId.ToString()), ("$event", eventId.ToString()));
        else Execute(db, tx, "DELETE FROM history WHERE id=$id", ("$id", item.Id));
    });

    public void ClearNotificationHistory() => Write((db, tx) => Execute(db, tx, """
        DELETE FROM history WHERE json_extract(row,'$.kind') IN ('Trigger','Delivered','Delivery failed')
        """));

    public void Trim(DateTimeOffset before) => Write((db, tx) =>
        Execute(db, tx, "DELETE FROM history WHERE time < $time", ("$time", Unix(before))));

    public IReadOnlyList<Delivery> Due(DateTimeOffset now) => Read(db =>
    {
        using var command = Command(db, null, "SELECT row FROM outbox WHERE due <= $time ORDER BY due LIMIT 24", ("$time", Unix(now)));
        using var rows = command.ExecuteReader();
        var result = new List<Delivery>();
        while (rows.Read()) result.Add(Decode<Delivery>(rows.GetString(0)));
        return result;
    });

    public bool IsPending(Delivery delivery) => Read(db =>
    {
        using var command = Command(db, null, "SELECT 1 FROM outbox WHERE event=$e AND channel=$c",
            ("$e", delivery.EventId.ToString()), ("$c", (int)delivery.Channel));
        return command.ExecuteScalar() is not null;
    });

    public void DeliveryResult(Delivery delivery, DateTimeOffset now, string message, bool success, DateTimeOffset? retry = null) =>
        Write((db, tx) =>
        {
            var evt = delivery.Event;
            using var command = retry is { } next
                ? Command(db, tx, "UPDATE outbox SET due=$d,row=$r WHERE event=$e AND channel=$c",
                    ("$e", delivery.EventId.ToString()), ("$c", (int)delivery.Channel), ("$d", Unix(next)),
                    ("$r", Encode(delivery with { Attempts = delivery.Attempts + 1, Next = next })))
                : Command(db, tx, "DELETE FROM outbox WHERE event=$e AND channel=$c",
                    ("$e", delivery.EventId.ToString()), ("$c", (int)delivery.Channel));
            if (command.ExecuteNonQuery() != 0 && HasNotification(db, tx, evt))
                AddHistory(db, tx, new(0, evt.WatchId, evt.Name, evt.Source, success ? "Delivered" : "Delivery failed",
                    now, message, null, null, delivery.Channel, evt.Id));
        });

    private static bool HasNotification(SqliteConnection db, SqliteTransaction tx, WatchEvent notification)
    {
        using var command = Command(db, tx, """
            SELECT 1 FROM history WHERE watch=$watch AND json_extract(row,'$.kind')='Trigger'
            AND (json_extract(row,'$.eventId')=$event OR (json_extract(row,'$.eventId') IS NULL AND time=$time)) LIMIT 1
            """, ("$watch", notification.WatchId.ToString()), ("$event", notification.Id.ToString()), ("$time", Unix(notification.Time)));
        return command.ExecuteScalar() is not null;
    }

    public T Settings<T>(string key, T fallback) => Read(db =>
    {
        using var command = Command(db, null, "SELECT value FROM settings WHERE key=$key", ("$key", key));
        return command.ExecuteScalar() is string value ? Decode<T>(value) : fallback;
    });

    public void Settings<T>(string key, T value, bool save) => Write((db, tx) =>
        Execute(db, tx, "INSERT INTO settings VALUES($key,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
            ("$key", key), ("$v", Encode(value))));

    private static WatchEntry? Get(SqliteConnection db, SqliteTransaction? tx, Guid id)
    {
        using var command = Command(db, tx, "SELECT config,status FROM watches WHERE id=$id", ("$id", id.ToString()));
        using var rows = command.ExecuteReader();
        return rows.Read() ? Entry(rows) : null;
    }

    private static WatchEntry Entry(SqliteDataReader rows) =>
        new(Decode<WatchConfig>(rows.GetString(0)), Decode<WatchStatus>(rows.GetString(1)));

    private static void Save(SqliteConnection db, SqliteTransaction tx, WatchConfig config, WatchStatus status) =>
        Execute(db, tx, """
            INSERT INTO watches VALUES($id,$c,$s,$v) ON CONFLICT(id)
            DO UPDATE SET config=excluded.config,status=excluded.status,version=excluded.version
            """, ("$id", config.Id.ToString()), ("$c", Encode(config)), ("$s", Encode(status)), ("$v", status.Version));

    private static void AddHistory(SqliteConnection db, SqliteTransaction tx, HistoryItem row) =>
        Execute(db, tx, "INSERT INTO history(watch,time,row) VALUES($watch,$time,$row)",
            ("$watch", row.WatchId.ToString()), ("$time", Unix(row.Time)), ("$row", Encode(row)));

    private T Read<T>(Func<SqliteConnection, T> read)
    {
        lock (gate)
        {
            using var connection = Open();
            return read(connection);
        }
    }

    private void Write(Action<SqliteConnection, SqliteTransaction> write)
    {
        lock (gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            write(connection, transaction);
            transaction.Commit();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Key, object? Value)[] values)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (key, value) in values) command.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Key, object? Value)[] values)
    {
        using var command = Command(db, tx, sql, values);
        command.ExecuteNonQuery();
    }

    private static long Unix(DateTimeOffset time) => time.ToUnixTimeMilliseconds();
    public static string Encode<T>(T item) => JsonSerializer.Serialize(item, Json);
    public static T Decode<T>(string text) => JsonSerializer.Deserialize<T>(text, Json) ?? throw new InvalidDataException("WATCH data is incomplete.");
}

