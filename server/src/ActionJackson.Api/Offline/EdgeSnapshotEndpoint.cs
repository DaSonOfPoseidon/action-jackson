using ActionJackson.Api.Admin;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data;

namespace ActionJackson.Api.Offline;

// GET /internal/edge/snapshot: what the edge answers the public reads from while the PC is down (Core's EdgeSnapshot). Only the edge
// may ask: a request without exactly one valid X-Edge-Key is a 404 that reads nothing, the answer of a path that is not mapped, so
// the path is not advertised (never a 401). The vehicle price list is in it and is never published.
//
// The path is outside /api on purpose. The edge proxies only /api and /api/* and adds its own key to every request it forwards, so
// a route under /api that trusted the key would be open to anyone through the edge. Nothing the edge forwards can reach this one.
internal static class EdgeSnapshotEndpoint
{
    public const string Path = "/internal/edge/snapshot";

    // Mapped for every method, so that no answer to an unkeyed request (a POST included) tells the path from an unmapped one. The admin's
    // cookie authentication never runs for it (NoCookieAuthentication): a request that carries the admin cookie would otherwise make the
    // middleware read the account from the database, or renew or clear the cookie, before the key is looked at, and the answer to a
    // request without the key reads nothing.
    public static WebApplication MapEdgeSnapshot(this WebApplication app)
    {
        app.Map(Path, HandleAsync).WithMetadata(NoCookieAuthentication.Instance);
        return app;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext http,
        IServiceProvider services,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        // First, before anything is read: no key, a wrong key, two keys, an empty one, or no Edge:Key set at all.
        if (!http.IsFromEdge())
        {
            return Results.NotFound();
        }

        if (!HttpMethods.IsGet(http.Request.Method))
        {
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        }

        var snapshot = await EdgeSnapshotReader.ReadAsync(services, clock.GetUtcNow(), cancellationToken);
        http.Response.Headers.CacheControl = "no-store";

        // Written with the contract's own serializer options, which the edge reads back with.
        return Results.Text(snapshot.ToJson(), "application/json");
    }
}

// Reads the snapshot. Each site is read through its own BusinessDbContext in one repeatable-read snapshot (ReadSnapshot), so the
// rules, the held times and the prices of a site are one picture whatever is written meanwhile. The reads are the ones the public
// endpoints make (BookingData.LoadRuleRowsAsync, PublicForms.LoadPriceBookAsync, CarPricing), shared and never copied.
internal static class EdgeSnapshotReader
{
    public static async Task<EdgeSnapshot> ReadAsync(IServiceProvider services, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lan = await ReadSiteAsync(SiteDbContexts.For(services, Site.Lan), Site.Lan, now, cancellationToken);
        var car = await ReadSiteAsync(SiteDbContexts.For(services, Site.Car), Site.Car, now, cancellationToken);
        return new EdgeSnapshot(EdgeSnapshot.CurrentVersion, now, lan, car);
    }

    private static Task<SiteSnapshot> ReadSiteAsync(BusinessDbContext db, Site site, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // The booking window is today (Chicago) up to DaysAhead days ahead. The held times are those that can still run into a
        // start of a bookable day: they end after Chicago's midnight of today, and start before the midnight after the last
        // day plus the longest booking (a start on the last day may run into the next morning).
        var options = SiteOptions.BookingFor(site);
        var today = BusinessTime.LocalDate(now);
        var lastDay = today.AddDays(options.Limits.DaysAhead);
        var heldFrom = BusinessTime.StartOfDay(today);
        var heldUntil = BusinessTime.StartOfDay(lastDay.AddDays(1)) + Availability.LongestBooking(options);

        return ReadSnapshot.ExecuteAsync(
            db,
            async token =>
            {
                var rows = await BookingData.LoadRuleRowsAsync(db, today, lastDay, heldFrom, heldUntil, token);

                // Lan's price book and car's vehicle prices, labor rate and install times: each site is given only what its public
                // answers read, and the other's parts are empty.
                IReadOnlyList<SnapshotCatalogItem> prices = [];
                decimal? laborRate = null;
                IReadOnlyList<SnapshotVehiclePrice> vehiclePrices = [];
                IReadOnlyDictionary<string, int>? installMinutes = null;
                if (site == Site.Lan)
                {
                    prices = SnapshotCatalogItem.Of(await PublicForms.LoadPriceBookAsync(db, token));
                }
                else
                {
                    var settings = await CarPricing.SettingsTextAsync(db, site, token);
                    laborRate = LaborRate.FromSettings(settings);
                    installMinutes = CarInstallLength.BaseMinutes(
                        settings,
                        CarOptions.Instance.Quote.Services,
                        options.Limits.InstallMinutes!);
                    var entries = await CarPricing.LoadKeyedEntriesAsync(db, _ => true, token);
                    vehiclePrices = [.. entries.Select(row => SnapshotVehiclePrice.Of(row.MakeKey, row.ModelKey, row.Entry))];
                }

                return new SiteSnapshot(
                    [.. rows.Openings.OrderBy(rule => rule.DayOfWeek).ThenBy(rule => rule.Opens)],
                    [.. rows.Blackouts.Order()],
                    [.. rows.Held.OrderBy(slot => slot.StartsAt).ThenBy(slot => slot.EndsAt).ThenBy(slot => slot.Kind, StringComparer.Ordinal)],
                    prices,
                    laborRate,
                    vehiclePrices,
                    installMinutes);
            },
            cancellationToken);
    }
}
