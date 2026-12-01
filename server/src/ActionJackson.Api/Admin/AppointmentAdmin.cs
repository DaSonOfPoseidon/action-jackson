using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// One row of the list: enough to find an appointment, never its notes or its details.
public sealed record AppointmentListItem(
    string Site,
    Guid Id,
    string Kind,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Status,
    string CustomerName,
    string CustomerEmail,
    string? QuoteNumber);

// Truncated is true when more appointments matched than the list holds.
public sealed record AppointmentList(IReadOnlyList<AppointmentListItem> Items, bool Truncated);

public sealed record AppointmentCustomerView(string Name, string Email, string? Phone, IReadOnlyList<string> AddressLines);

// One change of an appointment, newest first in the detail. A row whose two statuses are the same and that has
// no times changed the notes. The notes' text is never in it.
public sealed record AppointmentHistoryView(
    DateTimeOffset At,
    string Actor,
    string? FromStatus,
    string ToStatus,
    DateTimeOffset? FromStartsAt,
    DateTimeOffset? ToStartsAt);

public sealed record AppointmentDetail(
    string Site,
    Guid Id,
    string Kind,
    string KindLabel,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    int DurationMinutes,
    string Status,
    string? Notes,
    string? QuoteNumber,
    AppointmentCustomerView Customer,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<AppointmentHistoryView> History,
    IReadOnlyList<string> AllowedStatuses,
    IReadOnlyList<string> RescheduleStatuses);

// The open starts of one Chicago date for one appointment, as "HH:mm" local times.
public sealed record AppointmentStarts(string Date, string TimeZone, IReadOnlyList<string> Starts);

// The admin's view of appointments across the business sites. A list reads every site it names, each through that
// site's own context and never in one query; every write names exactly one site, taken from the route and checked
// against the two business sites. The route's site and id and every query and body value are untrusted. The
// status workflow and the opening rules live in Core and are only asked here (BookingRules is the same code the
// public booking asks, run with this appointment left out of the ones that hold a time).
public sealed class AppointmentAdmin(IServiceProvider services, CoreDbContext core, AdminAudit audit, TimeProvider clock)
{
    // The most appointments one list holds. A week of both sites is far below it.
    internal const int MaxItems = 1000;

    private const string NotFoundSentence = "There is no such appointment.";
    private const string ChangedSentence = "This appointment changed since you opened it; reload it.";
    private const string NothingSentence = "Nothing to change: the status, the notes and the time are what they already were.";

    private static readonly JsonSerializerOptions StoredOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<IResult> ListAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        // A parameter given twice reads as "lan,car", which no value matches: a 400, not a guess.
        var errors = AppointmentListQueryValidator.Validate(
            query["site"].ToString(),
            query["status"].ToString(),
            query["q"].ToString(),
            query["from"].ToString(),
            query["to"].ToString(),
            out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        // The Chicago dates From to To, both whole days (the validator keeps them far from the calendar's ends).
        var from = BusinessTime.StartOfDay(parsed!.From);
        var until = BusinessTime.StartOfDay(parsed.To.AddDays(1));

        var rows = new List<(Site Site, AppointmentListItem Item)>();
        foreach (var site in BusinessSites.All.Where(site => parsed.Site is null || parsed.Site == site))
        {
            var db = SiteDbContexts.For(services, site);
            foreach (var item in await ReadSiteAsync(db, parsed, from, until, cancellationToken))
            {
                rows.Add((site, item));
            }
        }

        // Soonest first, then the site's name, then the id (ordinal, so the database's collation never matters).
        var ordered = rows
            .OrderBy(row => row.Item.StartsAt)
            .ThenBy(row => row.Site.Schema(), StringComparer.Ordinal)
            .ThenBy(row => row.Item.Id.ToString(), StringComparer.Ordinal)
            .ToList();

        return Results.Json(new AppointmentList(
            [.. ordered.Take(MaxItems).Select(row => row.Item)],
            ordered.Count > MaxItems));
    }

    public async Task<IResult> GetAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var appointmentId))
        {
            return NotFound();
        }

        var detail = await FindAsync(parsedSite, appointmentId, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // The starts of one date that this appointment could move to: the public booking's rules, with the
    // appointment itself not counted as taking its own time.
    public async Task<IResult> StartsAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var appointmentId))
        {
            return NotFound();
        }

        // The date is read before anything is built around it: a date at the end of the calendar is a 400.
        if (!AdminDates.TryDate(http.Request.Query["date"].ToString(), out var date))
        {
            return Invalid("date", "Enter a date as YYYY-MM-DD.");
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var current = await db.Appointments
            .AsNoTracking()
            .Where(row => row.Id == appointmentId)
            .Select(row => new { row.Kind, row.StartsAt, row.EndsAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var rules = await BookingData.LoadRulesAsync(
            db,
            date,
            date,
            clock.GetUtcNow(),
            DaysAhead(parsedSite),
            cancellationToken,
            excluding: appointmentId);
        var starts = rules.OpenStarts(date, current.Kind, current.EndsAt - current.StartsAt);
        return Results.Json(new AppointmentStarts(
            Format(date),
            BusinessTime.ZoneId,
            [.. starts.Select(time => time.ToString("HH:mm", CultureInfo.InvariantCulture))]));
    }

    public async Task<IResult> PatchAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var appointmentId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<AppointmentPatchInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = AppointmentPatchValidator.Validate(input, out var patch);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        IResult? refusal = null;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // The check, the conditional write, the history row and the audit row are one transaction across
                // this site's schema and core: a row of either exists only for a change that was made.
                refusal = await BusinessTransaction.ExecuteAsync<IResult?>(
                    db,
                    core,
                    token => ApplyAsync(db, parsedSite, appointmentId, patch!, actor, ip, token),
                    cancellationToken);
                break;
            }
            catch (Exception e) when (attempt < BookingData.MaxAttempts && BookingData.IsDeadlock(e))
            {
                // Two writes that wait for each other's lock or insert: the database ended the deadlock by
                // cancelling this one, which rolled back whole. Decide it again, now that the other has committed.
            }
            catch (Exception e) when (BookingData.MapConstraintViolation(e) is { } conflict)
            {
                // The database's own refusals (an overlap, a second appointment for the quote) after the checks
                // passed: the same answers the checks give.
                return conflict;
            }
        }

        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, appointmentId, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // Inside the transaction. Returns the refusal, or null once the change is written.
    private async Task<IResult?> ApplyAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        AppointmentPatch patch,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        // Entities from an earlier attempt must not leak in: the contexts are scoped to the request.
        db.ChangeTracker.Clear();
        core.ChangeTracker.Clear();

        var current = await ReadCurrentAsync(db, id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        // The version the admin saw, as the database holds it (timestamptz, so UTC, to the microsecond).
        var expectedAt = patch.ExpectedUpdatedAt.ToUniversalTime();
        if (current.Status != patch.Expected || current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        var moves = patch.To is { } target && target != patch.Expected;
        var to = patch.To ?? patch.Expected;
        if (moves && !AppointmentWorkflow.IsAllowed(patch.Expected, to))
        {
            return Conflict($"This appointment is {Said(patch.Expected)}; it can't move to {Said(to)}.");
        }

        var duration = current.EndsAt - current.StartsAt;
        var timeChanged = patch.Reschedule is { } reschedule && reschedule.StartsAt != current.StartsAt;
        var notesChanged = patch.SetNotes && patch.Notes != current.Notes;
        if (timeChanged && !AppointmentWorkflow.CanReschedule(to))
        {
            return Conflict($"This appointment is {Said(to)}; it can't be given a new time.");
        }

        if (!moves && !timeChanged && !notesChanged)
        {
            return Conflict(NothingSentence);
        }

        var now = clock.GetUtcNow();
        var movesIntoBlocking = moves && AppointmentStatuses.IsBlocking(to) && !AppointmentStatuses.IsBlocking(patch.Expected);

        // A Rejected quote holds no appointment (the admin refuses to reject a quote that has an active one), so an appointment of
        // one does not take a holding status again. The quote's row is locked first, before the days': a rejection under way
        // and this move take turns.
        if (movesIntoBlocking && current.QuoteId is { } quoteId)
        {
            await BookingData.LockQuoteAsync(db, site, quoteId, cancellationToken);
            var quoteStatus = await db.Quotes.AsNoTracking().Where(q => q.Id == quoteId).Select(q => q.Status).SingleAsync(cancellationToken);
            if (quoteStatus == QuoteStatus.Rejected)
            {
                return Conflict("This appointment's quote is rejected. Reopen the quote first.");
            }
        }

        if (timeChanged || movesIntoBlocking)
        {
            var newDate = timeChanged ? patch.Reschedule!.Date : BusinessTime.LocalDate(current.StartsAt);

            // The date is compared with the window before anything is built around it, as the booking does.
            var daysAhead = DaysAhead(site);
            if (timeChanged)
            {
                switch (BookingRules.CheckWindow(newDate, now, daysAhead))
                {
                    case SlotCheck.Past:
                        return Invalid("date", "Choose a date and time that are still ahead.");
                    case SlotCheck.TooFarAhead:
                        return Invalid("date", $"Appointments can be booked up to {daysAhead} days ahead.");
                }
            }

            // The day locks of the old and the new date, earliest first: a booking takes one day lock, so no
            // two requests can wait for each other's day.
            var days = new SortedSet<DateOnly> { BusinessTime.LocalDate(current.StartsAt), newDate };
            foreach (var day in days)
            {
                await BookingData.LockDayAsync(db, site, day, cancellationToken);
            }

            // What was read before the locks is read again under them.
            var again = await ReadCurrentAsync(db, id, cancellationToken);
            if (again is null)
            {
                return NotFound();
            }

            if (again.Status != current.Status || again.UpdatedAt != current.UpdatedAt)
            {
                return Conflict(ChangedSentence);
            }

            var rules = await BookingData.LoadRulesAsync(db, newDate, newDate, now, daysAhead, cancellationToken, excluding: id);
            if (timeChanged)
            {
                var r = patch.Reschedule!;
                switch (rules.Check(r.Date, r.Time, current.Kind, duration))
                {
                    case SlotCheck.Past:
                        return Invalid("date", "Choose a date and time that are still ahead.");
                    case SlotCheck.TooFarAhead:
                        return Invalid("date", $"Appointments can be booked up to {daysAhead} days ahead.");
                    case SlotCheck.Blackout:
                        return Invalid("date", "We have no appointments on that date.");
                    case SlotCheck.Closed:
                        return Invalid("time", "We have no appointments at that time.");
                    case SlotCheck.Conflict:
                        return BookingData.TimeTaken();
                }
            }
            else if (rules.ConflictsWith(current.StartsAt, current.EndsAt, current.Kind))
            {
                // The time is kept (it was open when it was booked), so only a clash with another appointment
                // that holds its time refuses it.
                return BookingData.TimeTaken();
            }
        }

        // The write only lands while the appointment is still the one the admin saw (its status and its
        // updated_at, which every write moves): a second admin's save that got in between leaves nothing to update
        // here, and the row's lock makes the later one wait. A clock that has not moved past the last write is
        // stepped one microsecond on, so the version always changes.
        if (now <= current.UpdatedAt)
        {
            now = current.UpdatedAt.AddTicks(10);
        }

        var newStart = timeChanged ? patch.Reschedule!.StartsAt : current.StartsAt;
        var rows = await db.Appointments
            .Where(row => row.Id == id && row.Status == patch.Expected && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set =>
                {
                    set.SetProperty(row => row.UpdatedAt, now);
                    if (moves)
                    {
                        set.SetProperty(row => row.Status, to);
                    }

                    if (patch.SetNotes)
                    {
                        set.SetProperty(row => row.Notes, patch.Notes);
                    }

                    if (timeChanged)
                    {
                        set.SetProperty(row => row.StartsAt, newStart);
                        set.SetProperty(row => row.EndsAt, newStart + duration);
                    }
                },
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        // One row for the change, whatever it was: who, which statuses, which times. Never the notes' text.
        db.AppointmentHistory.Add(new AppointmentHistoryEntry
        {
            AppointmentId = id,
            At = now,
            Actor = actor,
            FromStatus = patch.Expected,
            ToStatus = to,
            FromStartsAt = timeChanged ? current.StartsAt : null,
            ToStartsAt = timeChanged ? newStart : null,
        });
        await db.SaveChangesAsync(cancellationToken);

        await audit.WriteForSiteAsync(
            site,
            AuditActions.AppointmentUpdate,
            AuditActions.AppointmentEntity,
            id.ToString(),
            actor,
            ip,
            new
            {
                from = patch.Expected.ToString(),
                to = to.ToString(),
                fromStartsAt = timeChanged ? current.StartsAt : (DateTimeOffset?)null,
                toStartsAt = timeChanged ? newStart : (DateTimeOffset?)null,
                notesChanged,
            },
            cancellationToken);
        return null;
    }

    private static Task<Current?> ReadCurrentAsync(BusinessDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Appointments
            .AsNoTracking()
            .Where(row => row.Id == id)
            .Select(row => new Current(row.Status, row.Kind, row.Notes, row.StartsAt, row.EndsAt, row.UpdatedAt, row.QuoteId))
            .SingleOrDefaultAsync(cancellationToken);

    // The query of one site. Up to MaxItems + 1 rows, so the caller can tell whether more matched.
    private static async Task<List<AppointmentListItem>> ReadSiteAsync(
        BusinessDbContext db,
        AppointmentListQuery query,
        DateTimeOffset from,
        DateTimeOffset until,
        CancellationToken cancellationToken)
    {
        var appointments = db.Appointments.AsNoTracking().Where(row => row.StartsAt >= from && row.StartsAt < until);
        if (query.Status is { } status)
        {
            appointments = appointments.Where(row => row.Status == status);
        }

        var rows =
            from a in appointments
            join c in db.Customers.AsNoTracking() on a.CustomerId equals c.Id
            join q in db.Quotes.AsNoTracking() on a.QuoteId equals q.Id into quotes
            from q in quotes.DefaultIfEmpty()
            select new
            {
                a.Id,
                a.Kind,
                a.StartsAt,
                a.EndsAt,
                a.Status,
                c.Name,
                c.Email,
                c.Phone,
                QuoteNumber = (string?)q.QuoteNumber,
            };

        if (query.Search is { } text)
        {
            // The search is text, not a pattern: %, _ and \ are escaped and so match themselves.
            var pattern = $"%{AdminText.EscapeLike(text)}%";
            rows = rows.Where(row =>
                EF.Functions.ILike(row.Name, pattern, "\\")
                || EF.Functions.ILike(row.Email, pattern, "\\")
                || (row.Phone != null && EF.Functions.ILike(row.Phone, pattern, "\\"))
                || (row.QuoteNumber != null && EF.Functions.ILike(row.QuoteNumber, pattern, "\\")));
        }

        var site = db.Site.Schema();
        var found = await rows
            .OrderBy(row => row.StartsAt)
            .ThenBy(row => row.Id)
            .Take(MaxItems + 1)
            .ToListAsync(cancellationToken);
        return
        [
            .. found.Select(row => new AppointmentListItem(
                site,
                row.Id,
                row.Kind,
                row.StartsAt,
                row.EndsAt,
                row.Status.ToString(),
                row.Name,
                row.Email,
                row.QuoteNumber)),
        ];
    }

    private async Task<AppointmentDetail?> FindAsync(Site site, Guid id, CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        var row = await db.Appointments.AsNoTracking().Where(a => a.Id == id).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var customer = await db.Customers.AsNoTracking().Where(c => c.Id == row.CustomerId).SingleAsync(cancellationToken);
        var quoteNumber = row.QuoteId is { } quoteId
            ? await db.Quotes.AsNoTracking().Where(q => q.Id == quoteId).Select(q => q.QuoteNumber).SingleOrDefaultAsync(cancellationToken)
            : null;

        // Newest first; the id (a version 7 uuid, so in time order) breaks a tie between two rows of one instant.
        var history = await db.AppointmentHistory
            .AsNoTracking()
            .Where(entry => entry.AppointmentId == id)
            .OrderByDescending(entry => entry.At)
            .ThenByDescending(entry => entry.Id)
            .ToListAsync(cancellationToken);

        var kindLabel = SiteOptions.Find(site)?.Booking.Kinds.LabelOf(row.Kind) ?? row.Kind;
        return new AppointmentDetail(
            site.Schema(),
            row.Id,
            row.Kind,
            kindLabel,
            row.StartsAt,
            row.EndsAt,
            (int)(row.EndsAt - row.StartsAt).TotalMinutes,
            row.Status.ToString(),
            row.Notes,
            quoteNumber,
            new AppointmentCustomerView(
                customer.Name,
                customer.Email,
                Blank(customer.Phone) ?? StoredPhone(row.Details),
                AddressLines(customer)),
            row.CreatedAt,
            row.UpdatedAt,
            [
                .. history.Select(entry => new AppointmentHistoryView(
                    entry.At,
                    entry.Actor,
                    entry.FromStatus?.ToString(),
                    entry.ToStatus.ToString(),
                    entry.FromStartsAt,
                    entry.ToStartsAt)),
            ],
            [.. AppointmentWorkflow.AllowedFrom(row.Status).Select(allowed => allowed.ToString())],
            [.. Enum.GetValues<AppointmentStatus>().Where(AppointmentWorkflow.CanReschedule).Select(allowed => allowed.ToString())]);
    }

    // The phone the customer gave when booking, kept in the appointment's details.
    private static string? StoredPhone(string json)
    {
        try
        {
            return Blank(JsonSerializer.Deserialize<StoredDetails>(json, StoredOptions)?.Phone);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static List<string> AddressLines(Customer customer)
    {
        var lines = new List<string>();
        foreach (var line in new[] { customer.AddressLine1, customer.AddressLine2 })
        {
            if (Blank(line) is { } text)
            {
                lines.Add(text);
            }
        }

        // "Austin, TX 78701": the city and state with a comma, then the postal code.
        var cityState = string.Join(", ", new[] { Blank(customer.City), Blank(customer.State) }.OfType<string>());
        var place = string.Join(' ', new[] { Blank(cityState), Blank(customer.PostalCode) }.OfType<string>());
        if (place.Length > 0)
        {
            lines.Add(place);
        }

        return lines;
    }

    // How far ahead a date may be: the site's own limit, or lan's for a site with no option lists yet (car).
    private static int DaysAhead(Site site) =>
        (SiteOptions.Find(site) ?? SiteOptions.For(Site.Lan)).Limits.Booking.DaysAhead;

    // "NoShow" as the middle of a sentence says it: "no show".
    private static string Said(AppointmentStatus status) => AdminText.Label(status).ToLowerInvariant();

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool TryRoute(string site, string id, out Site parsed, out Guid appointmentId)
    {
        appointmentId = default;
        parsed = default;

        // The hyphenated form only ("D"): no braces, no bare digits, no other way to spell the same id.
        return BusinessSites.TryParse(site, out parsed)
            && id.Length == 36
            && Guid.TryParseExact(id, "D", out appointmentId);
    }

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private sealed record Current(
        AppointmentStatus Status,
        string Kind,
        string? Notes,
        DateTimeOffset StartsAt,
        DateTimeOffset EndsAt,
        DateTimeOffset UpdatedAt,
        Guid? QuoteId);

    private sealed record StoredDetails(string? Phone);
}
