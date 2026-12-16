using System.Globalization;
using ActionJackson.Edge.Platform;
using Microsoft.Data.Sqlite;

namespace ActionJackson.Edge.Offline;

// The edge's one SQLite file (Edge:DataDir/edge.db), opened and brought to the current schema once, for every store that keeps something in
// it (the snapshot, the queue of requests taken in while the PC is down). WAL, and a schema that is a list of steps, one for each
// `user_version`: step n takes the database from version n to n + 1. A file from a newer edge is never touched and stops startup.
//
// A damaged file or a disk that refuses is not fatal: the sites and the proxy do not need the database, so the edge keeps running with
// Persistent false. The snapshot is then kept in memory only, and nothing is queued (a request is never kept in memory only: the 503 stays).
internal sealed class EdgeDatabase
{
    internal const string FileName = "edge.db";

    // Never edit a step that has shipped: add one.
    private static readonly Action<SqliteConnection>[] Steps =
    [
        connection => Execute(
            connection,
            "CREATE TABLE snapshot (id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL, as_of TEXT NOT NULL, fetched_at TEXT NOT NULL)"),

        // The queue of requests taken in while the PC was down (QueueStore has what each column is for). The CHECKs hold the promises the
        // code makes: a request that is not waiting any more keeps no body, address or user agent, and one that waits has them and its
        // email. The email and the quote number are cleared (NULL) 48 hours after the answer from a row that stays only to hold a booked
        // time until a snapshot has it.
        connection => Execute(
            connection,
            """
            CREATE TABLE queue (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                idempotency_key TEXT NOT NULL UNIQUE,
                site TEXT NOT NULL CHECK (site IN ('lan', 'car')),
                kind TEXT NOT NULL CHECK (kind IN ('consultation', 'booking')),
                request_hash TEXT NOT NULL,
                body BLOB,
                email TEXT,
                quote_number TEXT,
                appointment_kind TEXT,
                starts_at TEXT,
                ends_at TEXT,
                client_ip TEXT,
                user_agent TEXT,
                received_at TEXT NOT NULL,
                state TEXT NOT NULL CHECK (state IN ('pending', 'done', 'refused')),
                attempts INTEGER NOT NULL DEFAULT 0,
                next_attempt_at TEXT NOT NULL,
                answered_at TEXT,
                answer_status INTEGER,
                appointment_status TEXT,
                CHECK (state = 'pending' OR (body IS NULL AND client_ip IS NULL AND user_agent IS NULL)),
                CHECK (state <> 'pending' OR (body IS NOT NULL AND client_ip IS NOT NULL AND user_agent IS NOT NULL)),
                CHECK (state <> 'pending' OR email IS NOT NULL),
                CHECK (state = 'pending' OR answered_at IS NOT NULL)
            );
            CREATE INDEX queue_due ON queue (state, next_attempt_at);
            CREATE INDEX queue_email ON queue (site, email);
            """),
    ];

    private readonly string connectionString;

    public EdgeDatabase(EdgeSettings settings, ILogger<EdgeDatabase> logger)
    {
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(settings.DataDir, FileName),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        try
        {
            Prepare();
            Persistent = true;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Only the exception's type is logged, never its text (it can name a path).
            logger.LogError(
                "The edge's database could not be opened ({Exception}); the snapshot is kept in memory only and no request is queued.",
                e.GetType().Name);
        }
    }

    // The schema is current and the file takes writes. False for a file the edge could not open.
    public bool Persistent { get; }

    // A new connection, open. `durable` is for what must survive a power cut (the queue): in WAL a lower synchronous level can lose a
    // transaction that was committed, so the connection syncs the log on every commit. The caller disposes it.
    public SqliteConnection Open(bool durable = false)
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        if (durable)
        {
            Execute(connection, "PRAGMA synchronous=FULL");
        }

        return connection;
    }

    internal static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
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

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
