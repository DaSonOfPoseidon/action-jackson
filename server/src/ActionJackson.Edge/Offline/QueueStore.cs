using System.Globalization;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using Microsoft.Data.Sqlite;

namespace ActionJackson.Edge.Offline;

internal enum QueuedKind
{
    Consultation,
    Booking,
}

// A request the edge told "received" while the PC was down. It leaves the table only once the API has booked it, or kept its refusal for
// the admin (Done and Refused), and then 48 hours after that, or later for a booked time no snapshot has caught up with (QueueStore.DeleteOld).
// Pending is every other state, a request that is waiting.
internal enum QueueState
{
    Pending,
    Done,
    Refused,
}

// What is kept of a request at intake. The body is the exact bytes the client sent (the API hashes them, and the replay sends them
// again). The email is the one the API normalises (trimmed, lower-case); the quote number, kind, start and end are a booking's.
internal sealed record NewQueued(
    string Key,
    Site Site,
    QueuedKind Kind,
    string RequestHash,
    byte[] Body,
    string Email,
    string? QuoteNumber,
    string? AppointmentKind,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    string ClientIp,
    string UserAgent,
    DateTimeOffset ReceivedAt);

// A request still waiting, as the replay sends it.
internal sealed record QueuedRow(
    long Id,
    string Key,
    Site Site,
    QueuedKind Kind,
    byte[] Body,
    string ClientIp,
    string UserAgent,
    DateTimeOffset ReceivedAt,
    string? AppointmentKind,
    int Attempts);

// What a key's row remembers, whatever its state: enough to answer a retry of the same request again, and to tell another request from
// it. The body is gone once the row is answered, so the hash is what the retry is compared with.
internal sealed record QueuedAnswer(
    string RequestHash,
    Site Site,
    QueuedKind Kind,
    string? AppointmentKind,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt);

internal enum AdmissionKind
{
    // The request is on disk.
    Taken,

    // This key already has a row: Existing says what.
    Existing,

    // One of the queue's own rules refused it.
    Refused,

    // The queue holds as many unsent requests as it takes.
    Full,

    // There is no database to keep it in.
    Unavailable,
}

internal sealed record Admission(AdmissionKind Kind, QueuedAnswer? Existing = null, BookingRefusal? Refusal = null, long Id = 0);

// The queue of public writes the edge takes in while the PC is down (a consultation request, a booking), in the edge's database. The promise
// of the whole queue: a 202 is given only for a request that is on disk, and a request leaves the disk only when the API has booked it or
// kept its refusal. So every write is committed with the log synced (Open(durable: true)) before Admit returns, and a row is never deleted
// while it is Pending.
//
// The rules of intake (the 10-minute cooldown, the 24 hours, one booking for a quote, an open time) are decided inside Admit, under the same
// lock as the insert, so two requests that cannot both be taken in are never both told "received". Every write takes the lock; a read of
// held times (the availability list) takes none, since WAL readers see a committed state.
//
// What a row keeps of a customer is the email and the quote number, for 48 hours after it was answered (they are what the 24-hour rule and
// the cooldown ask: a day at most). The body, the client's address and the user agent go the moment it is answered (the table's CHECKs).
// Then the row is deleted, unless it still holds a booked time (below): it then stays with the email and the quote number cleared, and is
// deleted when it no longer does, so what identifies the customer is gone at 48 hours however long the time is held.
internal sealed class QueueStore
{
    // The most unsent requests the queue takes: a request that would be the next is the 503 it always was.
    internal const int MaxUnsent = 500;

    // How long a row keeps its email and quote number after it was answered, and how long at least it stays: a retry of its key is answered
    // from it, and its email is what the 24-hour rule asks.
    internal static readonly TimeSpan KeepAnswered = TimeSpan.FromHours(48);

    // A booked time stays held after the API's 201 until a snapshot at least this much later than the answer holds it (the edge's clock and
    // the API's differ by about this much at most), or until its end has passed.
    internal static readonly TimeSpan HoldAfterAnswer = TimeSpan.FromMinutes(5);

    // The wait after the nth failed send, doubled each time, from 1 minute to 60.
    internal static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(60);

    private const string StampFormat = "yyyy-MM-dd'T'HH':'mm':'ss'.'fffffff'Z'";

    private readonly EdgeDatabase database;
    private readonly object gate = new();

    public QueueStore(EdgeDatabase database) => this.database = database;

    // Whether there is a database to keep requests in.
    public bool Available => database.Persistent;

    // The instant as stored: UTC, a fixed width, so text order is time order.
    internal static string Stamp(DateTimeOffset instant) => instant.UtcDateTime.ToString(StampFormat, CultureInfo.InvariantCulture);

    internal static DateTimeOffset ParseStamp(string text) =>
        new(DateTime.ParseExact(text, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal), TimeSpan.Zero);

    // The wait before the next try after `attempts` failed sends.
    internal static TimeSpan Backoff(int attempts)
    {
        var wait = FirstBackoff;
        for (var step = 1; step < attempts && wait < MaxBackoff; step++)
        {
            wait *= 2;
        }

        return wait < MaxBackoff ? wait : MaxBackoff;
    }

    // Takes the request in when it can be, in one critical section: an existing row of its key answers first, then `rules` (the queue's
    // own refusals, over what the queue holds now), then the limit of unsent requests, then the insert. Taken means the row is
    // committed and synced. Any database failure is thrown to the caller, which answers the 503 and never a 202.
    public Admission Admit(NewQueued row, Func<QueueView, BookingRefusal?> rules)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(rules);
        if (!database.Persistent)
        {
            return new Admission(AdmissionKind.Unavailable);
        }

        lock (gate)
        {
            using var connection = database.Open(durable: true);
            var view = new QueueView(connection);
            if (view.Find(row.Key) is { } existing)
            {
                return new Admission(AdmissionKind.Existing, existing);
            }

            if (rules(view) is { } refusal)
            {
                return new Admission(AdmissionKind.Refused, Refusal: refusal);
            }

            if (view.Unsent() >= MaxUnsent)
            {
                return new Admission(AdmissionKind.Full);
            }

            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO queue (idempotency_key, site, kind, request_hash, body, email, quote_number, appointment_kind, starts_at, ends_at,
                    client_ip, user_agent, received_at, state, attempts, next_attempt_at)
                VALUES ($key, $site, $kind, $hash, $body, $email, $quote, $appointment_kind, $starts, $ends,
                    $ip, $agent, $received, 'pending', 0, $received)
                RETURNING id
                """;
            command.Parameters.AddWithValue("$key", row.Key);
            command.Parameters.AddWithValue("$site", row.Site.Schema());
            command.Parameters.AddWithValue("$kind", KindText(row.Kind));
            command.Parameters.AddWithValue("$hash", row.RequestHash);
            command.Parameters.AddWithValue("$body", row.Body);
            command.Parameters.AddWithValue("$email", row.Email);
            command.Parameters.AddWithValue("$quote", (object?)row.QuoteNumber ?? DBNull.Value);
            command.Parameters.AddWithValue("$appointment_kind", (object?)row.AppointmentKind ?? DBNull.Value);
            command.Parameters.AddWithValue("$starts", row.StartsAt is { } start ? Stamp(start) : DBNull.Value);
            command.Parameters.AddWithValue("$ends", row.EndsAt is { } end ? Stamp(end) : DBNull.Value);
            command.Parameters.AddWithValue("$ip", row.ClientIp);
            command.Parameters.AddWithValue("$agent", row.UserAgent);
            command.Parameters.AddWithValue("$received", Stamp(row.ReceivedAt));
            var id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            transaction.Commit();
            return new Admission(AdmissionKind.Taken, Id: id);
        }
    }

    // What the key's row remembers, or null when it has none (it never had one, or it was deleted: 48 hours after it was answered, or later while it held a booked time).
    public QueuedAnswer? Find(string key)
    {
        if (!database.Persistent)
        {
            return null;
        }

        using var connection = database.Open();
        return new QueueView(connection).Find(key);
    }

    // The times the queue holds for a site: its unsent bookings, and the ones the API booked (a 201 Scheduled) until a snapshot as of
    // `asOf` can be taken to know them, which is one at least HoldAfterAnswer after the answer, or until their end has passed (`now`). The
    // availability list and the intake of a booking both subtract these from what the snapshot offers. A NeedsReview or refused request
    // holds nothing.
    public IReadOnlyList<BookedSlot> HeldTimes(Site site, DateTimeOffset asOf, DateTimeOffset now)
    {
        if (!database.Persistent)
        {
            return [];
        }

        using var connection = database.Open();
        return new QueueView(connection).Held(site, asOf, now);
    }

    // The unsent request count (waiting), for the 500 limit.
    public int Unsent()
    {
        if (!database.Persistent)
        {
            return 0;
        }

        using var connection = database.Open();
        return new QueueView(connection).Unsent();
    }

    // The next waiting request that is due at `now` and comes after `afterId`, oldest first, or null.
    public QueuedRow? NextDue(DateTimeOffset now, long afterId)
    {
        if (!database.Persistent)
        {
            return null;
        }

        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, idempotency_key, site, kind, body, client_ip, user_agent, received_at, appointment_kind, attempts
            FROM queue
            WHERE state = 'pending' AND id > $after AND next_attempt_at <= $now
            ORDER BY id
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$after", afterId);
        command.Parameters.AddWithValue("$now", Stamp(now));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new QueuedRow(
            reader.GetInt64(0),
            reader.GetString(1),
            SiteOf(reader.GetString(2)),
            KindOf(reader.GetString(3)),
            (byte[])reader.GetValue(4),
            reader.GetString(5),
            reader.GetString(6),
            ParseStamp(reader.GetString(7)),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetInt32(9));
    }

    // Whether any waiting request is due at `now`.
    public bool AnyDue(DateTimeOffset now)
    {
        if (!database.Persistent)
        {
            return false;
        }

        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM queue WHERE state = 'pending' AND next_attempt_at <= $now)";
        command.Parameters.AddWithValue("$now", Stamp(now));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    // The API booked the request (a 201) or kept its refusal (a 4xx with X-Refusal-Kept): it is answered, and the body, the address and the
    // user agent go with the same statement. `appointmentStatus` is a booking's `Scheduled` or `NeedsReview`. Does nothing for a row that
    // is not waiting. Returns whether it changed one.
    public bool Answer(long id, QueueState state, DateTimeOffset now, int status, string? appointmentStatus)
    {
        if (state == QueueState.Pending)
        {
            throw new ArgumentOutOfRangeException(nameof(state), state, "A request is answered as done or refused.");
        }

        lock (gate)
        {
            using var connection = database.Open(durable: true);
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE queue
                SET state = $state, body = NULL, client_ip = NULL, user_agent = NULL, answered_at = $now, answer_status = $status,
                    appointment_status = $appointment_status
                WHERE id = $id AND state = 'pending'
                """;
            command.Parameters.AddWithValue("$state", state == QueueState.Done ? "done" : "refused");
            command.Parameters.AddWithValue("$now", Stamp(now));
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$appointment_status", (object?)appointmentStatus ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery() == 1;
        }
    }

    // The send failed for this request alone (the API is up): count an attempt and wait before the next one. Returns the attempts so far.
    public int Failed(long id, DateTimeOffset now)
    {
        lock (gate)
        {
            using var connection = database.Open(durable: true);
            using var read = connection.CreateCommand();
            read.CommandText = "SELECT attempts FROM queue WHERE id = $id AND state = 'pending'";
            read.Parameters.AddWithValue("$id", id);
            if (read.ExecuteScalar() is not long before)
            {
                return 0;
            }

            var attempts = (int)before + 1;
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE queue SET attempts = $attempts, next_attempt_at = $next WHERE id = $id AND state = 'pending'";
            command.Parameters.AddWithValue("$attempts", attempts);
            command.Parameters.AddWithValue("$next", Stamp(now + Backoff(attempts)));
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
            return attempts;
        }
    }

    // What happens to a row 48 hours after it was answered, in one transaction. Its email and quote number are cleared, always: they are
    // what identifies the customer, and nothing reads them after a day. The row is deleted unless it still holds a booked time: a `Scheduled`
    // booking the API took, until a snapshot at least HoldAfterAnswer after the answer is held (`snapshotAsOf`, null with none held at all:
    // then it is held, however long that takes) or until its end has passed. Deleting it earlier would let the API's booking be offered and
    // taken again while the API is down and no snapshot knows it. Never a waiting one. Returns how many rows were deleted.
    public int DeleteOld(DateTimeOffset now, DateTimeOffset? snapshotAsOf)
    {
        if (!database.Persistent)
        {
            return 0;
        }

        lock (gate)
        {
            using var connection = database.Open(durable: true);
            using var transaction = connection.BeginTransaction();
            var cutoff = Stamp(now - KeepAnswered);

            using var clear = connection.CreateCommand();
            clear.Transaction = transaction;
            clear.CommandText = """
                UPDATE queue SET email = NULL, quote_number = NULL
                WHERE state <> 'pending' AND answered_at < $cutoff AND (email IS NOT NULL OR quote_number IS NOT NULL)
                """;
            clear.Parameters.AddWithValue("$cutoff", cutoff);
            clear.ExecuteNonQuery();

            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = $"DELETE FROM queue WHERE state <> 'pending' AND answered_at < $cutoff AND NOT {HoldsItsTime}";
            delete.Parameters.AddWithValue("$cutoff", cutoff);
            BindHold(delete, now, snapshotAsOf);
            var deleted = delete.ExecuteNonQuery();
            transaction.Commit();
            return deleted;
        }
    }

    // A row that is done as a booked time that is still held: `Scheduled`, its end ahead ($now), and no snapshot known to have it ($after
    // is the latest answer time such a snapshot's as-of covers, or NULL when none is held). Held and DeleteOld ask the same thing.
    private const string HoldsItsTime =
        "(kind = 'booking' AND state = 'done' AND IFNULL(appointment_status, '') = 'Scheduled' AND IFNULL(ends_at, '') > $now AND ($after IS NULL OR answered_at > $after))";

    private static void BindHold(SqliteCommand command, DateTimeOffset now, DateTimeOffset? snapshotAsOf)
    {
        command.Parameters.AddWithValue("$now", Stamp(now));
        command.Parameters.AddWithValue("$after", snapshotAsOf is { } asOf ? Stamp(asOf - HoldAfterAnswer) : DBNull.Value);
    }

    internal static string KindText(QueuedKind kind) => kind == QueuedKind.Consultation ? "consultation" : "booking";

    private static QueuedKind KindOf(string text) => text == "consultation" ? QueuedKind.Consultation : QueuedKind.Booking;

    private static Site SiteOf(string text) =>
        BusinessSites.TryParse(text, out var site) ? site : throw new InvalidOperationException("The queue holds a row of an unknown site.");

    // The reads the queue's rules make, over one connection (so inside Admit they see what the lock protects).
    internal sealed class QueueView(SqliteConnection connection)
    {
        public QueuedAnswer? Find(string key)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT request_hash, site, kind, appointment_kind, starts_at, ends_at FROM queue WHERE idempotency_key = $key";
            command.Parameters.AddWithValue("$key", key);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new QueuedAnswer(
                    reader.GetString(0),
                    SiteOf(reader.GetString(1)),
                    KindOf(reader.GetString(2)),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : ParseStamp(reader.GetString(4)),
                    reader.IsDBNull(5) ? null : ParseStamp(reader.GetString(5)))
                : null;
        }

        public int Unsent() => (int)Count("SELECT COUNT(*) FROM queue WHERE state = 'pending'", []);

        // A consultation of this site and email, waiting or sent, that the edge received after `since`.
        public bool ConsultationSince(Site site, string email, DateTimeOffset since) =>
            Count(
                "SELECT COUNT(*) FROM queue WHERE site = $site AND email = $email AND kind = 'consultation' AND state IN ('pending', 'done') AND received_at > $since",
                [("$site", site.Schema()), ("$email", email), ("$since", Stamp(since))]) > 0;

        // A booking of this site and email that is still waiting, however long ago it was received.
        public bool BookingUnsent(Site site, string email) =>
            Count(
                "SELECT COUNT(*) FROM queue WHERE site = $site AND email = $email AND kind = 'booking' AND state = 'pending'",
                [("$site", site.Schema()), ("$email", email)]) > 0;

        // A booking of this site and email that the API booked (a 201, whatever its status) and the edge received after `since`.
        public bool BookingBookedSince(Site site, string email, DateTimeOffset since) =>
            Count(
                "SELECT COUNT(*) FROM queue WHERE site = $site AND email = $email AND kind = 'booking' AND state = 'done' AND received_at > $since",
                [("$site", site.Schema()), ("$email", email), ("$since", Stamp(since))]) > 0;

        // A booking of this site for this quote number that is still waiting.
        public bool QuoteUnsent(Site site, string quoteNumber) =>
            Count(
                "SELECT COUNT(*) FROM queue WHERE site = $site AND quote_number = $quote AND kind = 'booking' AND state = 'pending'",
                [("$site", site.Schema()), ("$quote", quoteNumber)]) > 0;

        public IReadOnlyList<BookedSlot> Held(Site site, DateTimeOffset asOf, DateTimeOffset now)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT starts_at, ends_at, appointment_kind FROM queue
                WHERE site = $site AND kind = 'booking' AND starts_at IS NOT NULL AND (state = 'pending' OR {HoldsItsTime})
                ORDER BY id
                """;
            command.Parameters.AddWithValue("$site", site.Schema());
            BindHold(command, now, asOf);
            using var reader = command.ExecuteReader();
            var held = new List<BookedSlot>();
            while (reader.Read())
            {
                held.Add(new BookedSlot(ParseStamp(reader.GetString(0)), ParseStamp(reader.GetString(1)), reader.GetString(2)));
            }

            return held;
        }

        private long Count(string sql, (string Name, string Value)[] parameters)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }
}
