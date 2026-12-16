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
// The snapshot's table is in the edge's database (EdgeDatabase), which holds the queue of taken-in requests too; the snapshot's row is
// the snapshot's own text, the instant it is as of, and when it was fetched: never the key, and nothing about a visitor.
internal sealed class SnapshotStore
{
    // How far ahead of the edge's own clock a snapshot's asOf may be (two machines' clocks never agree to the second).
    internal static readonly TimeSpan MaxClockSkew = TimeSpan.FromHours(1);

    private readonly EdgeDatabase database;
    private readonly TimeProvider clock;
    private readonly TimeSpan maxAge;
    private readonly ILogger<SnapshotStore> logger;
    private readonly object writer = new();
    private volatile EdgeSnapshot? current;
    private bool persistent;
    private DateTimeOffset? persistedAsOf;

    public SnapshotStore(EdgeDatabase database, EdgeSettings settings, TimeProvider clock, ILogger<SnapshotStore> logger)
    {
        this.database = database;
        this.clock = clock;
        this.logger = logger;
        maxAge = settings.SnapshotMaxAge;

        if (database.Persistent)
        {
            try
            {
                current = LoadStored();
                persistedAsOf = current?.AsOf;
                persistent = true;
            }
            catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
            {
                // The file opened but cannot be read: the edge keeps its snapshot in memory only (the next refresh fills it). Only the
                // exception's type is logged, never its text.
                logger.LogError("The stored snapshot could not be read ({Exception}); the edge keeps its snapshot in memory only.", e.GetType().Name);
            }
        }
    }

    // The snapshot held now, whatever its age, or null.
    public EdgeSnapshot? Current => current;

    // The as-of of the newest snapshot that is on disk (read at start, or written by Offer), or null for none. A snapshot used from memory
    // because its write failed is not this: a restart loads the one on disk, so what depends on a snapshot surviving one (the queue's holds
    // of booked times: QueueStore.DeleteOld) asks this and not Current.
    public DateTimeOffset? PersistedAsOf
    {
        get
        {
            lock (writer)
            {
                return persistedAsOf;
            }
        }
    }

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
                    persistedAsOf = snapshot.AsOf;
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

    // The stored row, read the way the API's text is read. A row that no longer reads (a newer contract, a truncated file) is
    // logged and ignored.
    private EdgeSnapshot? LoadStored()
    {
        using var connection = database.Open();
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
        using var connection = database.Open();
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

}
