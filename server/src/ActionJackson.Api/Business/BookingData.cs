using System.Globalization;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ActionJackson.Api.Business;

// What BookingData.LoadRuleRowsAsync read: the weekday rules, the blackout dates and the held (blocking) times.
internal sealed record RuleRows(IReadOnlyList<OpeningRule> Openings, IReadOnlyList<DateOnly> Blackouts, IReadOnlyList<BookedSlot> Held);

// What the public booking and the admin's appointment changes share, so there is one copy: the day lock, the
// rules loaded for BookingRules, the database's refusals and their 409 answers, and the deadlock retry's test.
internal static class BookingData
{
    // The constraints of the appointments table (see BusinessSchemaSql and the Initial migration of lan).
    internal const string NoOverlapConstraint = "appointments_no_overlap";
    internal const string QuoteIndex = "ix_appointments_quote_id";

    // A write is decided again, this many attempts in all, when the database cancels it to end a deadlock.
    internal const int MaxAttempts = 3;

    private const string ExclusionViolation = "23P01";
    private const string DeadlockDetected = "40P01";
    private const string SerializationFailure = "40001";

    // True when the error is, or wraps, a Postgres deadlock or serialization failure. EF's default execution
    // strategy wraps these in an InvalidOperationException ("likely due to a transient failure").
    internal static bool IsDeadlock(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            if (e is PostgresException { SqlState: DeadlockDetected or SerializationFailure })
            {
                return true;
            }
        }

        return false;
    }

    // The 409 for a write the database refused: an overlap with another appointment, or a second
    // appointment for a quote. Null for any other error. These happen only when the checks passed in two
    // requests that no lock made take turns, and answer the same as the checks do.
    internal static IResult? MapConstraintViolation(Exception error)
    {
        var postgres = error as PostgresException ?? (error as DbUpdateException)?.InnerException as PostgresException;
        if (postgres is null)
        {
            return null;
        }

        if (IsTimeTaken(error))
        {
            return TimeTaken();
        }

        if (UniqueNumber.IsUniqueViolation(error, QuoteIndex))
        {
            return QuoteBooked();
        }

        return null;
    }

    // True when the error is the database's refusal of an overlap with another appointment (the exclusion constraint), alone: the
    // time was taken after the checks passed. A replay is saved as a NeedsReview for it, and an ordinary booking answers its 409.
    internal static bool IsTimeTaken(Exception error)
    {
        var postgres = error as PostgresException ?? (error as DbUpdateException)?.InnerException as PostgresException;
        return postgres is { SqlState: ExclusionViolation, ConstraintName: NoOverlapConstraint };
    }

    // The rules for the dates first..last: the weekday rules, the blackout dates among them, and the
    // blocking appointments that touch them. Appointments are at most 12 hours long, and a date's starts
    // may overlap the day before and after, so the window has a day of margin on each side. The appointment
    // named by `excluding` is left out of the blocking ones: it is the one being moved.
    internal static async Task<BookingRules> LoadRulesAsync(
        BusinessDbContext db,
        DateOnly first,
        DateOnly last,
        DateTimeOffset now,
        int daysAhead,
        CancellationToken cancellationToken,
        Guid? excluding = null)
    {
        var from = BusinessTime.StartOfDay(first).AddDays(-1);
        var until = BusinessTime.StartOfDay(last.AddDays(1)).AddDays(1);
        var rows = await LoadRuleRowsAsync(db, first, last, from, until, cancellationToken, excluding);
        return new BookingRules(rows.Openings, rows.Blackouts.ToHashSet(), rows.Held, now, daysAhead);
    }

    // The rows behind BookingRules: every weekday rule, the blackout dates from blackoutsFrom (to blackoutsTo when given, else with no
    // end), and the blocking appointments that end after heldFrom (and start before heldUntil when given): their start, end and kind
    // and nothing else. The one reading of them, for the availability list and for the offline snapshot, which each choose their own
    // window.
    internal static async Task<RuleRows> LoadRuleRowsAsync(
        BusinessDbContext db,
        DateOnly blackoutsFrom,
        DateOnly? blackoutsTo,
        DateTimeOffset heldFrom,
        DateTimeOffset? heldUntil,
        CancellationToken cancellationToken,
        Guid? excluding = null)
    {
        AppointmentStatus[] blocking = [.. AppointmentStatuses.Blocking];

        var openings = await db.AvailabilityRules
            .AsNoTracking()
            .Select(rule => new OpeningRule(rule.DayOfWeek, rule.Opens, rule.Closes, rule.SlotMinutes))
            .ToListAsync(cancellationToken);
        var blackoutRows = db.BlackoutDates.AsNoTracking().Where(blackout => blackout.Date >= blackoutsFrom);
        if (blackoutsTo is { } blackoutsEnd)
        {
            blackoutRows = blackoutRows.Where(blackout => blackout.Date <= blackoutsEnd);
        }

        var blackouts = await blackoutRows.Select(blackout => blackout.Date).ToListAsync(cancellationToken);
        var heldRows = db.Appointments
            .AsNoTracking()
            .Where(a => blocking.Contains(a.Status) && a.EndsAt > heldFrom && a.Id != excluding);
        if (heldUntil is { } heldEnd)
        {
            heldRows = heldRows.Where(a => a.StartsAt < heldEnd);
        }

        var held = await heldRows.Select(a => new BookedSlot(a.StartsAt, a.EndsAt, a.Kind)).ToListAsync(cancellationToken);
        return new RuleRows(openings, blackouts, held);
    }

    // Held until the transaction ends: two writes for one Chicago date take turns.
    internal static Task LockDayAsync(BusinessDbContext db, Site site, DateOnly date, CancellationToken cancellationToken)
    {
        var key = $"{site.Schema()}:day:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    // The quote's row, locked FOR SHARE until the transaction ends, so that whoever puts an appointment on the quote (the public
    // booking, or an admin giving an appointment a holding status again) and an admin rejecting the quote take turns. The
    // rejection updates the same row and then looks for an active appointment in a statement of its own: whichever gets the row
    // first, the other waits and then sees it (the booking, or the move, finds the quote Rejected; the rejection finds the
    // appointment). A read made after the wait sees the committed row. In the order of every writer: the email's lock, the key's,
    // this one, the days'. The schema is one of two literal names, never text from a request.
    internal static Task LockQuoteAsync(BusinessDbContext db, Site site, string quoteNumber, CancellationToken cancellationToken) =>
        site switch
        {
            Site.Lan => db.Database.ExecuteSqlAsync($"SELECT 1 FROM lan.quotes WHERE quote_number = {quoteNumber} FOR SHARE", cancellationToken),
            Site.Car => db.Database.ExecuteSqlAsync($"SELECT 1 FROM car.quotes WHERE quote_number = {quoteNumber} FOR SHARE", cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(site), site, "This site has no business tables."),
        };

    internal static Task LockQuoteAsync(BusinessDbContext db, Site site, Guid quoteId, CancellationToken cancellationToken) =>
        site switch
        {
            Site.Lan => db.Database.ExecuteSqlAsync($"SELECT 1 FROM lan.quotes WHERE id = {quoteId} FOR SHARE", cancellationToken),
            Site.Car => db.Database.ExecuteSqlAsync($"SELECT 1 FROM car.quotes WHERE id = {quoteId} FOR SHARE", cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(site), site, "This site has no business tables."),
        };

    internal static IResult TimeTaken() =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: PublicRefusals.TimeTakenMessage);

    internal static IResult QuoteBooked() =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: PublicRefusals.QuoteBookedMessage);
}
