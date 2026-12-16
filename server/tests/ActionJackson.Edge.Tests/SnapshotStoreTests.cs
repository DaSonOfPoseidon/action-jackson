using ActionJackson.Core.Offline;
using ActionJackson.Edge.Offline;
using ActionJackson.Edge.Platform;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ActionJackson.Edge.Tests;

public sealed class SnapshotStoreTests : IDisposable
{
    private readonly DataDir data = new();
    private readonly FakeTimeProvider time = new(Snaps.AsOf.AddHours(1));
    private readonly LogSink logs = new();

    public void Dispose() => data.Dispose();

    private EdgeSettings Settings(params (string, string?)[] more)
    {
        var values = new Dictionary<string, string?>
        {
            ["Edge:Key"] = new string('k', 32),
            ["Edge:ApiUrl"] = "http://127.0.0.1:9",
            ["Edge:DataDir"] = data.Path,
        };
        foreach (var (name, value) in more)
        {
            values[name] = value;
        }

        return EdgeSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    private SnapshotStore Open(params (string, string?)[] more)
    {
        var settings = Settings(more);
        var factory = new LoggerFactory([logs]);
        return new SnapshotStore(new EdgeDatabase(settings, factory.CreateLogger<EdgeDatabase>()), settings, time, factory.CreateLogger<SnapshotStore>());
    }

    private static string Path(DataDir dir) => System.IO.Path.Combine(dir.Path, EdgeDatabase.FileName);

    private static long Pragma(string file, string pragma)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA " + pragma;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void Run(string file, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_new_store_has_no_snapshot_and_a_database_in_wal_mode_at_version_2()
    {
        var store = Open();

        Assert.Null(store.Current);
        Assert.Null(store.Usable());
        Assert.Equal(2, Pragma(Path(data), "user_version"));
        using var connection = new SqliteConnection($"Data Source={Path(data)};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", command.ExecuteScalar());
    }

    [Fact]
    public void An_offered_snapshot_is_held_and_a_new_store_on_the_same_folder_has_it()
    {
        var first = Open();
        var snapshot = Snaps.Sample();

        Assert.Equal(OfferResult.Taken, first.Offer(snapshot, snapshot.ToJson()));

        Assert.Equal(snapshot.AsOf, first.Current!.AsOf);
        var second = Open();
        Assert.Equal(snapshot.ToJson(), second.Current!.ToJson());
    }

    [Fact]
    public void The_persisted_snapshot_is_the_one_on_disk_and_a_write_that_fails_leaves_it_where_it_was()
    {
        var store = Open();
        Assert.Null(store.PersistedAsOf);
        var first = Snaps.Sample();
        store.Offer(first, first.ToJson());
        Assert.Equal(first.AsOf, store.PersistedAsOf);
        Assert.Equal(first.AsOf, Open().PersistedAsOf);

        // The disk refuses the next one: it is used from memory, but a restart would have the first.
        Run(Path(data), "DROP TABLE snapshot");
        var second = Snaps.Sample(asOf: Snaps.AsOf.AddMinutes(10));
        Assert.Equal(OfferResult.Taken, store.Offer(second, second.ToJson()));

        Assert.Equal(second.AsOf, store.Current!.AsOf);
        Assert.Equal(first.AsOf, store.PersistedAsOf);
    }

    [Fact]
    public void A_snapshot_that_is_not_newer_by_the_apis_clock_is_not_taken()
    {
        var store = Open();
        var held = Snaps.Sample();
        store.Offer(held, held.ToJson());

        var older = Snaps.Sample(asOf: Snaps.AsOf.AddMinutes(-1));
        var same = Snaps.Sample();

        Assert.Equal(OfferResult.NotNewer, store.Offer(older, older.ToJson()));
        Assert.Equal(OfferResult.NotNewer, store.Offer(same, same.ToJson()));
        Assert.Equal(Snaps.AsOf, store.Current!.AsOf);
        Assert.Equal(Snaps.AsOf, Open().Current!.AsOf);

        var newer = Snaps.Sample(asOf: Snaps.AsOf.AddMinutes(5));
        Assert.Equal(OfferResult.Taken, store.Offer(newer, newer.ToJson()));
        Assert.Equal(newer.AsOf, Open().Current!.AsOf);
    }

    [Fact]
    public void A_snapshot_from_the_future_by_the_edges_clock_is_never_taken_so_it_cannot_shut_out_the_correct_ones()
    {
        var store = Open();
        var wrong = Snaps.Sample(asOf: time.GetUtcNow().AddDays(30));
        var right = Snaps.Sample();

        Assert.Equal(OfferResult.FromTheFuture, store.Offer(wrong, wrong.ToJson()));
        Assert.Null(store.Current);
        Assert.Equal(OfferResult.Taken, store.Offer(right, right.ToJson()));
        Assert.Equal(OfferResult.Taken, store.Offer(Snaps.Sample(asOf: time.GetUtcNow().AddMinutes(30)), Snaps.Sample(asOf: time.GetUtcNow().AddMinutes(30)).ToJson()));
    }

    [Fact]
    public void A_stored_snapshot_from_the_future_is_ignored_at_start()
    {
        Open();
        var wrong = Snaps.Sample(asOf: time.GetUtcNow().AddDays(30));
        Run(Path(data), $"INSERT INTO snapshot (id, json, as_of, fetched_at) VALUES (1, '{wrong.ToJson()}', 'x', 'y')");

        var store = Open();

        Assert.Null(store.Current);
        Assert.Contains(logs.Lines, line => line.Message.Contains("from the future"));
    }

    [Fact]
    public void The_row_is_one_row_holding_the_text_the_instant_and_when_it_was_fetched_and_never_the_key()
    {
        var store = Open();
        var first = Snaps.Sample();
        var second = Snaps.Sample(asOf: Snaps.AsOf.AddMinutes(5));
        store.Offer(first, first.ToJson());
        store.Offer(second, second.ToJson());

        using var connection = new SqliteConnection($"Data Source={Path(data)};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, as_of, fetched_at, (SELECT COUNT(*) FROM snapshot) FROM snapshot";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt64(0));
        Assert.Equal(second.AsOf.UtcDateTime, DateTime.Parse(reader.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind));
        Assert.Equal(time.GetUtcNow().UtcDateTime, DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind));
        Assert.Equal(1, reader.GetInt64(3));
    }

    [Fact]
    public void A_stored_row_that_no_longer_reads_is_logged_and_ignored()
    {
        Open();
        Run(Path(data), "INSERT INTO snapshot (id, json, as_of, fetched_at) VALUES (1, '{\"version\":9}', 'x', 'y')");

        var store = Open();

        Assert.Null(store.Current);
        Assert.Contains(logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("no longer readable"));
        var fresh = Snaps.Sample();
        Assert.Equal(OfferResult.Taken, store.Offer(fresh, fresh.ToJson()));
        Assert.Equal(fresh.AsOf, Open().Current!.AsOf);
    }

    [Fact]
    public void A_snapshot_is_usable_until_it_is_older_than_the_longest_age_by_the_edges_clock()
    {
        var store = Open(("Edge:SnapshotMaxAge", "1.00:00:00"));
        var snapshot = Snaps.Sample();
        store.Offer(snapshot, snapshot.ToJson());

        Assert.NotNull(store.Usable());
        time.SetUtcNow(snapshot.AsOf.AddDays(1));
        Assert.NotNull(store.Usable());
        time.SetUtcNow(snapshot.AsOf.AddDays(1).AddSeconds(1));
        Assert.Null(store.Usable());
        Assert.NotNull(store.Current);
    }

    [Fact]
    public void A_database_of_a_newer_version_stops_startup_and_is_not_touched()
    {
        Open();
        Run(Path(data), "PRAGMA user_version = 3");

        var failure = Assert.Throws<InvalidOperationException>(() => Open());

        Assert.Contains("Edge:DataDir", failure.Message);
        Assert.Equal(3, Pragma(Path(data), "user_version"));
    }

    [Fact]
    public void A_database_of_version_1_keeps_its_snapshot_through_the_step_that_adds_the_queue()
    {
        // What the edge before the queue left in its data folder: the snapshot's table at user_version 1, with a snapshot in it.
        var snapshot = Snaps.Sample();
        Run(Path(data), "CREATE TABLE snapshot (id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL, as_of TEXT NOT NULL, fetched_at TEXT NOT NULL)");
        Run(Path(data), $"INSERT INTO snapshot (id, json, as_of, fetched_at) VALUES (1, '{snapshot.ToJson()}', 'x', 'y')");
        Run(Path(data), "PRAGMA user_version = 1");

        var store = Open();

        Assert.Equal(snapshot.ToJson(), store.Current!.ToJson());
        Assert.Equal(2, Pragma(Path(data), "user_version"));
        Run(Path(data), "SELECT COUNT(*) FROM queue");
        Assert.Equal(snapshot.ToJson(), Open().Current!.ToJson());
    }

    [Fact]
    public void A_file_that_is_not_a_database_does_not_stop_the_edge_and_the_snapshot_is_kept_in_memory()
    {
        File.WriteAllText(Path(data), new string('x', 4096));

        var store = Open();

        Assert.Null(store.Current);
        Assert.Contains(logs.Lines, line => line.Level == LogLevel.Error);
        var snapshot = Snaps.Sample();
        Assert.Equal(OfferResult.Taken, store.Offer(snapshot, snapshot.ToJson()));
        Assert.Equal(snapshot.AsOf, store.Current!.AsOf);
    }
}
