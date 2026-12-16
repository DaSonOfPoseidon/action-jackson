using System.Globalization;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Http;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Edge.Platform;

namespace ActionJackson.Edge.Offline;

// The public reads the edge can answer itself while the PC is down.
internal enum OfflineRead
{
    LanAvailability,
    CarAvailability,
    LanPricing,
    LanCalculate,
    CarCalculate,
}

// The five public reads answered from the snapshot (GET /api/{lan|car}/availability, GET /api/lan/quotes/pricing, POST
// /api/{lan|car}/quotes/calculate): the API's own answer, computed by the same Core code from the snapshot and the edge's clock (never
// the snapshot's asOf: the days and starts are those of today, not of the day it was made). Status codes and JSON are the API's,
// the 400s included. Everything else under /api is never answered here.
//
// Every answer says how old its data is (X-Data-As-Of, the snapshot's instant in UTC) and is never cached. The API's rate limits apply
// to these answers, per client address.
internal sealed class OfflineReads(EdgeSettings settings, TimeProvider clock, OfflineRateLimits limits, QueueStore queue, ILogger<OfflineReads> logger)
{
    public const string AsOfHeader = "X-Data-As-Of";

    // The five reads, by their exact path. The API's routing matches ignoring case and is not fussy about one trailing slash; nothing
    // else (a different segment, an extra one, another method) is a read.
    public static OfflineRead? Match(HttpRequest request)
    {
        var path = request.Path.Value;
        if (path is null)
        {
            return null;
        }

        if (path.Length > 1 && path[^1] == '/')
        {
            path = path[..^1];
        }

        if (HttpMethods.IsGet(request.Method))
        {
            if (Same(path, "/api/lan/availability"))
            {
                return OfflineRead.LanAvailability;
            }

            if (Same(path, "/api/car/availability"))
            {
                return OfflineRead.CarAvailability;
            }

            return Same(path, "/api/lan/quotes/pricing") ? OfflineRead.LanPricing : null;
        }

        if (HttpMethods.IsPost(request.Method))
        {
            if (Same(path, "/api/lan/quotes/calculate"))
            {
                return OfflineRead.LanCalculate;
            }

            return Same(path, "/api/car/quotes/calculate") ? OfflineRead.CarCalculate : null;
        }

        return null;
    }

    // Whether a request that was forwarded and answered is a write the snapshot should follow: not a read, not a beacon, and not one of
    // the POSTs that only read (a price check, public or the admin's quote builder, and the length of a car install).
    public static bool ChangesData(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
        {
            return false;
        }

        var path = request.Path.Value ?? string.Empty;
        var trimmed = path.TrimEnd('/');
        if (Match(request) is not null
            || IsBeacon(path)
            || Same(trimmed, "/api/car/appointments/length")
            || trimmed.EndsWith("/calculate", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase);
    }

    // POST /api/{site}/beacon: sent on every page and 60 times a minute at most for each address; it writes nothing a snapshot holds.
    private static bool IsBeacon(string path)
    {
        var parts = path.TrimEnd('/').Split('/');
        return parts.Length == 4 && parts[0].Length == 0 && Same(parts[1], "api") && Same(parts[3], "beacon");
    }

    public bool NeedsBody(OfflineRead read) => read is OfflineRead.LanCalculate or OfflineRead.CarCalculate;

    // Writes the answer for `read` from the snapshot, in place of whatever the response held. `body` is what the client sent (at most
    // 32 KB and one byte: the proxy read that much before it forwarded), and only a POST has one.
    public async Task AnswerAsync(HttpContext context, OfflineRead read, EdgeSnapshot snapshot, ReadOnlyMemory<byte> body)
    {
        var response = context.Response;
        response.Clear();
        response.Headers[AsOfHeader] = snapshot.AsOf.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        response.Headers.CacheControl = "no-store";

        var connection = context.Connection;
        var client = ClientIpSource.Resolve(
            connection.RemoteIpAddress,
            connection.LocalPort,
            settings.TunnelPort,
            context.Request.Headers[EdgeHeaders.CfConnectingIp]);
        var policy = read is OfflineRead.LanCalculate or OfflineRead.CarCalculate ? RatePolicies.QuoteCalculate : RatePolicies.CatalogRead;
        if (!limits.TryAcquire(policy, client, out var retryAfter))
        {
            if (retryAfter is { } wait)
            {
                response.Headers.RetryAfter = RatePolicies.RetryAfterSeconds(wait);
            }

            await Results.Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                title: "Too Many Requests",
                detail: RatePolicies.Get(policy).Detail).ExecuteAsync(context);
            return;
        }

        var result = read switch
        {
            OfflineRead.LanAvailability => AvailabilityList(context.Request, Site.Lan, snapshot),
            OfflineRead.CarAvailability => AvailabilityList(context.Request, Site.Car, snapshot),
            OfflineRead.LanPricing => TypedResults.Ok(PricingResponse.From(snapshot.Lan.ToPriceBook(), SiteOptions.For(Site.Lan))),
            OfflineRead.LanCalculate => await LanCalculateAsync(context, snapshot.Lan, body),
            _ => await CarCalculateAsync(context, snapshot.Car, body),
        };
        await result.ExecuteAsync(context);
    }

    // The availability list: the query's rules and the answer are Core's (Availability), over rules built from the snapshot with the
    // edge's clock, so a day that was past the window when the snapshot was made is answered by its rules, blackout dates and held times,
    // and the times the queue holds (HeldTimes: bookings taken in and not yet sent, and sent ones no snapshot knows yet), the same ones the
    // intake of a booking refuses, so the page does not offer a time the intake would turn away. Each site sees only its own queue.
    private IResult AvailabilityList(HttpRequest request, Site site, EdgeSnapshot snapshot)
    {
        var options = SiteOptions.BookingFor(site);
        var now = clock.GetUtcNow();
        var parsed = Core.Booking.Availability.Parse(name => request.Query[name].ToArray(), BusinessTime.LocalDate(now), options);
        if (parsed.Query is not { } query)
        {
            return Results.ValidationProblem(parsed.Errors.ToDictionary());
        }

        if (query.IsEmpty)
        {
            return TypedResults.Ok(new AvailabilityResponse(BusinessTime.ZoneId, []));
        }

        return TypedResults.Ok(Core.Booking.Availability.Answer(HeldTimes.Rules(snapshot, site, HeldOrNone(site, snapshot, now), now), query));
    }

    // The times the queue holds. A queue that cannot be read (the database failed) must not take a read the snapshot can answer down with it:
    // the list is the snapshot's alone and the failure is logged (the type only). The intake cannot take a booking then either (it answers 503),
    // so no request is told "received" for a time this list offered.
    private IReadOnlyList<BookedSlot> HeldOrNone(Site site, EdgeSnapshot snapshot, DateTimeOffset now)
    {
        try
        {
            return queue.HeldTimes(site, snapshot.AsOf, now);
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.LogError("The queue's held times could not be read ({Exception}); the list is the snapshot's alone.", e.GetType().Name);
            return [];
        }
    }

    private async Task<IResult> LanCalculateAsync(HttpContext context, SiteSnapshot data, ReadOnlyMemory<byte> body)
    {
        var (input, failure) = await ReadAsync<CalculateInput>(context, body);
        if (failure is not null)
        {
            return failure;
        }

        var outcome = PublicCalculations.Lan(input, SiteOptions.For(Site.Lan), data.ToPriceBook());
        if (outcome.Errors is { } errors)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        if (outcome.Unavailable is { } unavailable)
        {
            logger.LogError("Pricing is not available: the active catalog item {Code} is missing from the snapshot.", unavailable.Code);
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                detail: "Pricing isn't available right now. Please try again later.");
        }

        return TypedResults.Ok(outcome.Answer!);
    }

    private async Task<IResult> CarCalculateAsync(HttpContext context, SiteSnapshot data, ReadOnlyMemory<byte> body)
    {
        var (input, failure) = await ReadAsync<CarCalculateInput>(context, body);
        if (failure is not null)
        {
            return failure;
        }

        // The entries of a make and model and the labor rate come from the snapshot, through the one function the API's price also uses.
        var outcome = await PublicCalculations.CarAsync(
            input,
            BusinessTime.NewestModelYear(clock.GetUtcNow()),
            (makeKey, modelKey, _) => Task.FromResult((data.EntriesFor(makeKey, modelKey), data.LaborRate)),
            context.RequestAborted);
        return outcome.Errors is { } errors ? Results.ValidationProblem(errors.ToDictionary()) : TypedResults.Ok(outcome.Answer!);
    }

    // The body the way the API reads it (Core's JsonBodyReader: at most 32 KB, JSON only, strict), then its refusal as the API's document.
    private static async Task<(T? Value, IResult? Failure)> ReadAsync<T>(HttpContext context, ReadOnlyMemory<byte> body)
        where T : class
    {
        var request = context.Request;
        using var stream = new MemoryStream(body.ToArray(), writable: false);
        var (bytes, problem) = await JsonBodyReader.ReadBytesAsync(request.ContentType, request.ContentLength, stream, context.RequestAborted);
        if (problem is null)
        {
            (var value, problem) = JsonBodyReader.Parse<T>(bytes);
            if (problem is null)
            {
                return (value, null);
            }
        }

        return (null, ProblemResult(problem));
    }

    // A 400 about a value is a validation problem keyed by its JSON path; the other refusals are a problem with their sentence. This is
    // the API's own mapping (Api/Business/JsonBody.Result), so the documents are the same.
    internal static IResult ProblemResult(BodyProblem problem) => problem switch
    {
        { Errors: { } errors } => Results.ValidationProblem(errors.ToDictionary(error => error.Key, error => error.Value)),
        _ => Results.Problem(statusCode: problem.Status, detail: problem.Detail),
    };

    private static bool Same(string path, string route) => path.Equals(route, StringComparison.OrdinalIgnoreCase);
}
