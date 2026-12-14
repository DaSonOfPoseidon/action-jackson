using System.Globalization;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Platform;
using Microsoft.Data.Sqlite;

namespace ActionJackson.Edge.Offline;

internal enum OfferResult
{
    Taken,
    NotNewer,
    FromTheFuture,
}

// The edge's one piece of state: the last snapshot the API gave it (Core's EdgeSnapshot), kept in memory for the offline answers and in
// SQLite (Edge:DataDir/edge.db) so a restart while the PC is down still has it. The snapshot in memory is one immutable object that
// is swapped whole, so a reader never sees half of a new one; a refresh writes the row first and swaps afterwards.
//
// The database is the edge's own and later units add their tables to it: the schema is a list of steps, one for each `user_version`.
// Nothing in it is the key or anything about a visitor: the snapshot's own text, the instant it is as of, and when it was fetched.
internal sealed class SnapshotStore
{
    internal const string FileName = "edge.db";

    // How far ahead of the edge's own clock a snapshot's asOf may be (two machines' clocks never agree to the second).
    internal static readonly TimeSpan MaxClockSkew = TimeSpan.FromHours(1);

    // Step n takes the database from user_version n to n + 1. Never edit a step that has shipped: add one.
    private static readonly Action<SqliteConnection>[] Steps =
    [
        connection => Execute(
            connection,
            "CREATE TABLE snapshot (id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL, as_of TEXT NOT NULL, fetched_at TEXT NOT NULL)"),
    ];

    private readonly string connectionString;
    private readonly TimeProvider clock;
    private readonly TimeSpan maxAge;
    private readonly ILogger<SnapshotStore> logger;
    private readonly object writer = new();
    private volatile EdgeSnapshot? current;
    private bool persistent;

    public SnapshotStore(EdgeSettings settings, TimeProvider clock, ILogger<SnapshotStore> logger)
    {
        this.clock = clock;
        this.logger = logger;
        maxAge = settings.SnapshotMaxAge;
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(settings.DataDir, FileName),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        try
        {
            Prepare();
            persistent = true;
            current = LoadStored();
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            // A damaged file or a disk that refuses: the sites and the proxy do not need it, so the edge runs with the snapshot in memory
            // only (the next refresh fills it). Only the exception's type is logged, never its text.
            logger.LogError("The snapshot database could not be opened ({Exception}); the edge keeps its snapshot in memory only.", e.GetType().Name);
        }
    }

    // The snapshot held now, whatever its age, or null.
    public EdgeSnapshot? Current => current;

    // The snapshot the offline answers may use: the one held, when it is not older than Edge:SnapshotMaxAge by the edge's clock (a
    // snapshot from the API's own future is not too old), else null and the caller answers as it does with none.
    public EdgeSnapshot? Usable()
    {
        var held = current;
        return held is not null && clock.GetUtcNow() - held.AsOf <= maxAge ? held : null;
    }

    // Takes a snapshot the refresher fetched, when it is newer than the one held (by the API's clock, not by arrival order: a slow
    // answer must not replace a newer one). The row is written first; when the write fails the snapshot is still used from memory.
    // A snapshot from the future (the PC's clock was wrong when it was made) is never taken: it would be "newer" than every correct
    // one after it until the real time caught up, and its age would be negative, so it would never age out.
    public OfferResult Offer(EdgeSnapshot snapshot, string json)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(json);
        lock (writer)
        {
            if (snapshot.AsOf - clock.GetUtcNow() > MaxClockSkew)
            {
                return OfferResult.FromTheFuture;
            }

            if (current is { } held && snapshot.AsOf <= held.AsOf)
            {
                return OfferResult.NotNewer;
            }

            if (persistent)
            {
                try
                {
                    Save(snapshot, json);
                }
                catch (SqliteException e)
                {
                    logger.LogError("The snapshot could not be written to the database ({Exception}); it is used from memory.", e.GetType().Name);
                }
            }

            current = snapshot;
            return OfferResult.Taken;
        }
    }

    // user_version 0 is a new file: create it and walk the steps. A file from a newer edge is never touched.
    private void Prepare()
    {
        using var connection = Open();
        Execute(connection, "PRAGMA journal_mode=WAL");
        var version = Scalar(connection, "PRAGMA user_version");
        if (version > Steps.Length)
        {
            throw new InvalidOperationException(
                $"Edge:DataDir holds a database of version {version}, which this edge (version {Steps.Length}) cannot read. Use a data folder of its own.");
        }

        for (var step = (int)version; step < Steps.Length; step++)
        {
            using var transaction = connection.BeginTransaction();
            Steps[step](connection);
            Execute(connection, $"PRAGMA user_version = {step + 1}");
            transaction.Commit();
        }
    }

    // The stored row, read the way the API's text is read. A row that no longer reads (a newer contract, a truncated file) is
    // logged and ignored.
    private EdgeSnapshot? LoadStored()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM snapshot WHERE id = 1";
        if (command.ExecuteScalar() is not string json)
        {
            return null;
        }

        try
        {
            var stored = EdgeSnapshot.Read(json);
            if (stored.AsOf - clock.GetUtcNow() > MaxClockSkew)
            {
                logger.LogWarning("The stored snapshot is from the future by the edge's clock and is ignored.");
                return null;
            }

            return stored;
        }
        catch (EdgeSnapshotException)
        {
            logger.LogWarning("The stored snapshot is no longer readable and is ignored.");
            return null;
        }
    }

    private void Save(EdgeSnapshot snapshot, string json)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO snapshot (id, json, as_of, fetched_at) VALUES (1, $json, $as_of, $fetched_at)
            ON CONFLICT (id) DO UPDATE SET json = excluded.json, as_of = excluded.as_of, fetched_at = excluded.fetched_at
            """;
        command.Parameters.AddWithValue("$json", json);
        command.Parameters.AddWithValue("$as_of", snapshot.AsOf.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$fetched_at", clock.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
