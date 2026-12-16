using System.Globalization;
using System.Text;
using System.Text.Json;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Http;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Validation;
using ActionJackson.Edge.Platform;
using Microsoft.Data.Sqlite;

namespace ActionJackson.Edge.Offline;

// One of the four public writes the edge queues: a site's consultation request or booking.
internal readonly record struct QueuedWrite(Site Site, QueuedKind Kind)
{
    public string Endpoint => Kind == QueuedKind.Consultation ? IdempotencyKeys.ConsultationEndpoint(Site) : IdempotencyKeys.AppointmentEndpoint(Site);

    public string Policy => Kind == QueuedKind.Consultation ? RatePolicies.ConsultationCreate : RatePolicies.Booking;
}

// Takes a public write in while the PC is down: the consultation requests of lan and car and their bookings (lan's three kinds and car's
// consultation), the only writes a customer is told "we have your request" for. The promise: it answers 202 only for a request that is on
// disk (QueueStore.Admit returns after the commit), and every other answer is a refusal the API would give, or the 503 it always was.
// Quotes, a car install (its length needs its quote), every other write, a booking with no usable snapshot, and anything while the queue
// has no database or holds 500 unsent requests are not taken: the caller answers the 503.
//
// The order is the API's: the rate limit, the Idempotency-Key (a bad one is a 400, a missing one gets a new UUID), the body (413, 415), the
// key's existing row (the same request is the same 202, another is the 422), the parse and the Core validator (the 400), and then the
// queue's own rules inside QueueStore.Admit, under the lock of the insert: the cooldown of a consultation, the quote's one booking, the
// 24 hours and an open time for a booking. Whatever is answered here has X-Queued (true for the 202, false for a refusal) and no-store.
//
// The API's mail library refuses a few addresses the validator takes (PublicForms.CheckRecipient); that check is not in Core, so such a
// request is taken in here, and the API keeps its refusal for the admin when the request is sent.
internal sealed class OfflineIntake(
    EdgeSettings settings,
    TimeProvider clock,
    OfflineRateLimits limits,
    QueueStore queue,
    SnapshotStore snapshots,
    ILogger<OfflineIntake> logger)
{
    public const string QueuedHeader = "X-Queued";

    // The longest user agent kept: the API cuts at the same length.
    internal const int MaxUserAgent = 200;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // The four writes, by exact path: POST /api/{lan|car}/{consultations|appointments}. As the API's routing does, the match ignores case and
    // allows one trailing slash.
    public static QueuedWrite? Match(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method) || request.Path.Value is not { } path)
        {
            return null;
        }

        if (path.Length > 1 && path[^1] == '/')
        {
            path = path[..^1];
        }

        foreach (var site in BusinessSites.All)
        {
            if (Same(path, $"/api/{site.Schema()}/consultations"))
            {
                return new QueuedWrite(site, QueuedKind.Consultation);
            }

            if (Same(path, $"/api/{site.Schema()}/appointments"))
            {
                return new QueuedWrite(site, QueuedKind.Booking);
            }
        }

        return null;
    }

    // Answers the request and returns true, or returns false when it is not taken in and nothing has been written: the 503 stays. `body` is
    // what the client sent, at most 32 KB and one byte (the proxy read that much before it forwarded).
    public async Task<bool> AnswerAsync(HttpContext context, QueuedWrite write, ReadOnlyMemory<byte> body)
    {
        if (!queue.Available)
        {
            return false;
        }

        if (await TakeInAsync(context, write, body))
        {
            return true;
        }

        // Not taken in: nothing of this attempt (the headers a refusal would have had) stays on what the caller answers next.
        context.Response.Clear();
        return false;
    }

    private async Task<bool> TakeInAsync(HttpContext context, QueuedWrite write, ReadOnlyMemory<byte> body)
    {
        var response = context.Response;
        response.Clear();
        response.Headers[QueuedHeader] = "false";
        response.Headers.CacheControl = "no-store";

        var request = context.Request;
        var connection = context.Connection;
        var client = ClientIpSource.Resolve(
            connection.RemoteIpAddress,
            connection.LocalPort,
            settings.TunnelPort,
            request.Headers[EdgeHeaders.CfConnectingIp]);
        if (!limits.TryAcquire(write.Policy, client, out var retryAfter))
        {
            if (retryAfter is { } wait)
            {
                response.Headers.RetryAfter = RatePolicies.RetryAfterSeconds(wait);
            }

            await Results.Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                title: "Too Many Requests",
                detail: RatePolicies.Get(write.Policy).Detail).ExecuteAsync(context);
            return true;
        }

        var keyRead = IdempotencyKeys.Read(request.Headers[IdempotencyKeys.Header]);
        if (!keyRead.Valid)
        {
            await Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [IdempotencyKeys.Header] = [IdempotencyKeys.BadKeyMessage],
            }).ExecuteAsync(context);
            return true;
        }

        using var stream = new MemoryStream(body.ToArray(), writable: false);
        var (bytes, bodyProblem) = await JsonBodyReader.ReadBytesAsync(request.ContentType, request.ContentLength, stream, context.RequestAborted);
        if (bodyProblem is not null)
        {
            await OfflineReads.ProblemResult(bodyProblem).ExecuteAsync(context);
            return true;
        }

        var key = keyRead.Key ?? Guid.NewGuid().ToString("D");
        var hash = IdempotencyKeys.Hash(write.Endpoint, bytes.Span);

        // A retry gets its first answer before anything is checked, so a rule below cannot turn it into a refusal.
        if (!Guard(() => queue.Find(key), write, out var found))
        {
            return false;
        }

        if (await TryAnswerExistingAsync(context, write, hash, found))
        {
            return true;
        }

        var now = clock.GetUtcNow();
        var parsed = write.Kind == QueuedKind.Consultation ? ParseConsultation(write.Site, bytes, now) : ParseBooking(write.Site, bytes);
        switch (parsed)
        {
            case { Problem: { } problem }:
                await problem.ExecuteAsync(context);
                return true;
            case { NotQueued: true }:
                return false;
        }

        var snapshot = snapshots.Usable();
        if (write.Kind == QueuedKind.Booking && snapshot is null)
        {
            // Whether a time is open is the snapshot's to say: with none, the booking is the 503 it always was.
            return false;
        }

        var row = new NewQueued(
            key,
            write.Site,
            write.Kind,
            hash,
            bytes.ToArray(),
            parsed.Email!,
            parsed.Booking?.QuoteNumber,
            parsed.Booking?.Kind,
            parsed.Booking?.StartsAt,
            parsed.Booking?.EndsAt,
            ClientIpSource.Format(client),
            UserAgentOf(request),
            now);

        // The insert fails for a full disk or a file the edge cannot write: nothing was told "received", and the answer is the 503.
        if (!Guard(() => queue.Admit(row, view => Rules(view, write, row, parsed.Booking, snapshot, now)), write, out var admission))
        {
            return false;
        }

        switch (admission!.Kind)
        {
            case AdmissionKind.Taken:
                logger.LogInformation("A {Kind} request for {Site} was queued as row {Id}.", write.Kind, write.Site.Schema(), admission.Id);
                await WriteQueuedAsync(context, write.Kind, row.AppointmentKind, row.StartsAt, row.EndsAt);
                return true;
            case AdmissionKind.Existing:
                // The same key arrived together with this request and its row was written first: answered as a retry.
                return await TryAnswerExistingAsync(context, write, hash, admission.Existing);
            case AdmissionKind.Refused:
                await Refusal(admission.Refusal!).ExecuteAsync(context);
                return true;
            default:
                // Full or no database: not queued, never a 202 for a request that is not on disk.
                return false;
        }
    }

    // Runs a read or write of the queue. A database failure is logged (only the exception's type: its text can name a path) and is
    // `false`: the caller does not answer 202.
    private bool Guard<T>(Func<T> action, QueuedWrite write, out T? result)
    {
        try
        {
            result = action();
            return true;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.LogError("The queue could not be used for a {Kind} request for {Site} ({Exception}).", write.Kind, write.Site.Schema(), e.GetType().Name);
            result = default;
            return false;
        }
    }

    // The same request that was taken in is the same 202 again, with its first answer's body, and another one using the key is the API's 422.
    private async Task<bool> TryAnswerExistingAsync(HttpContext context, QueuedWrite write, string hash, QueuedAnswer? existing)
    {
        if (existing is null)
        {
            return false;
        }

        if (existing.Site == write.Site && existing.Kind == write.Kind && string.Equals(existing.RequestHash, hash, StringComparison.Ordinal))
        {
            await WriteQueuedAsync(context, existing.Kind, existing.AppointmentKind, existing.StartsAt, existing.EndsAt);
        }
        else
        {
            await Results.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                detail: IdempotencyKeys.DifferentRequestMessage).ExecuteAsync(context);
        }

        return true;
    }

    // The queue's own rules, in the API's order, inside the lock of the insert. A time is checked last, over the snapshot and what the queue
    // holds, by the edge's clock.
    private static BookingRefusal? Rules(
        QueueStore.QueueView view,
        QueuedWrite write,
        NewQueued row,
        BookingRequest? booking,
        EdgeSnapshot? snapshot,
        DateTimeOffset now)
    {
        if (write.Kind == QueuedKind.Consultation)
        {
            return view.ConsultationSince(write.Site, row.Email, now - PublicRefusals.ConsultationCooldown)
                ? new BookingRefusal(StatusCodes.Status429TooManyRequests, null, PublicRefusals.CooldownMessage)
                : null;
        }

        if (view.QuoteUnsent(write.Site, booking!.QuoteNumber))
        {
            return BookingRefusal.Conflict(PublicRefusals.QuoteBookedMessage);
        }

        if (view.BookingUnsent(write.Site, row.Email) || view.BookingBookedSince(write.Site, row.Email, now - PublicRefusals.BookingInterval))
        {
            return new BookingRefusal(StatusCodes.Status429TooManyRequests, null, PublicRefusals.BookingIntervalMessage);
        }

        var options = SiteOptions.BookingFor(write.Site);
        var rules = HeldTimes.Rules(snapshot!, write.Site, view.Held(write.Site, snapshot!.AsOf, now), now);
        var check = rules.Check(booking.Date, booking.Time, booking.Kind, booking.Duration);
        return PublicRefusals.ForTime(check, options.Limits.DaysAhead);
    }

    private static IResult Refusal(BookingRefusal refusal) =>
        refusal.Field is { } field
            ? Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [refusal.Message] })
            : Results.Problem(statusCode: refusal.Status, detail: refusal.Message);

    // What a parse and the validator made of the body: the email the rules ask by, a booking's checked request, or the refusal to answer.
    private sealed record Parsed(string? Email = null, BookingRequest? Booking = null, IResult? Problem = null, bool NotQueued = false);

    private static Parsed ParseConsultation(Site site, ReadOnlyMemory<byte> body, DateTimeOffset now)
    {
        if (site == Site.Lan)
        {
            var (input, failure) = JsonBodyReader.Parse<ConsultationInput>(body);
            if (failure is not null)
            {
                return new Parsed(Problem: OfflineReads.ProblemResult(failure));
            }

            var errors = ConsultationValidator.Validate(input, SiteOptions.For(Site.Lan));
            return errors.IsValid
                ? new Parsed(CustomerRules.NormalizeEmail(input!.Customer!.Email!))
                : new Parsed(Problem: Results.ValidationProblem(errors.ToDictionary()));
        }

        var (carInput, carFailure) = JsonBodyReader.Parse<CarConsultationInput>(body);
        if (carFailure is not null)
        {
            return new Parsed(Problem: OfflineReads.ProblemResult(carFailure));
        }

        var carErrors = CarConsultationValidator.Validate(carInput, CarOptions.Instance, BusinessTime.NewestModelYear(now));
        return carErrors.IsValid
            ? new Parsed(CustomerRules.NormalizeEmail(carInput!.Customer!.Email!))
            : new Parsed(Problem: Results.ValidationProblem(carErrors.ToDictionary()));
    }

    private static Parsed ParseBooking(Site site, ReadOnlyMemory<byte> body)
    {
        var (input, failure) = JsonBodyReader.Parse<BookingInput>(body);
        if (failure is not null)
        {
            return new Parsed(Problem: OfflineReads.ProblemResult(failure));
        }

        // A car install is as long as its quote says, which the edge does not have: it is not taken in.
        if (site == Site.Car && input?.Kind == BookingKinds.CarInstall)
        {
            return new Parsed(NotQueued: true);
        }

        var validation = BookingValidator.Validate(input, SiteOptions.BookingFor(site));
        return validation.Errors.IsValid
            ? new Parsed(validation.Request!.Email, validation.Request)
            : new Parsed(Problem: Results.ValidationProblem(validation.Errors.ToDictionary()));
    }

    // 202, X-Queued: true and no-store. A consultation says only that it was queued; a booking also says what, so the page can show it: the
    // kind and the start and end as UTC instants. No number and no reference: there is none yet.
    private static async Task WriteQueuedAsync(HttpContext context, QueuedKind kind, string? appointmentKind, DateTimeOffset? startsAt, DateTimeOffset? endsAt)
    {
        var response = context.Response;
        response.Clear();
        response.StatusCode = StatusCodes.Status202Accepted;
        response.Headers[QueuedHeader] = "true";
        response.Headers.CacheControl = "no-store";
        response.ContentType = "application/json";
        var json = kind == QueuedKind.Booking && startsAt is { } start && endsAt is { } end
            ? JsonSerializer.Serialize(new QueuedBooking(true, appointmentKind!, Instant(start), Instant(end)), Web)
            : JsonSerializer.Serialize(new QueuedConsultation(true), Web);
        await response.WriteAsync(json, Encoding.UTF8, context.RequestAborted);
    }

    private static string Instant(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture);

    // The user agent as the replay can send it: printable ASCII only (Kestrel takes bytes that HttpClient refuses to send, and a row that
    // could not be sent would never leave the queue), cut at the API's own length. Empty when there is none; the API says "Unknown".
    internal static string UserAgentOf(HttpRequest request)
    {
        var text = new string([.. request.Headers.UserAgent.ToString().Where(c => c is >= ' ' and <= '~')]).Trim();
        return text.Length > MaxUserAgent ? text[..MaxUserAgent] : text;
    }

    private static bool Same(string path, string route) => path.Equals(route, StringComparison.OrdinalIgnoreCase);

    private sealed record QueuedConsultation(bool Queued);

    private sealed record QueuedBooking(bool Queued, string Kind, string StartsAt, string EndsAt);
}
