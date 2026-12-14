using System.Text;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Pricing;
using Microsoft.AspNetCore.Http;

namespace ActionJackson.Edge.Tests;

// Snapshots for the tests, built from Core's records and written through the contract's own serializer, and a stand-in for the API's
// two endpoints the edge reads on its own (the snapshot and /healthz).
internal static class Snaps
{
    // Monday 23 November 2026, noon in Chicago.
    public static readonly DateTimeOffset AsOf = new(2026, 11, 23, 18, 0, 0, TimeSpan.Zero);

    public static readonly IReadOnlyDictionary<string, decimal> Prices = new Dictionary<string, decimal>
    {
        [PriceCodes.Cat6] = 100m,
        [PriceCodes.Cat6a] = 150m,
        [PriceCodes.Coax] = 150m,
        [PriceCodes.Fiber] = 150m,
        [PriceCodes.ApMount] = 50m,
        [PriceCodes.EthernetRelocation] = 25m,
        [PriceCodes.MediaPanel] = 100m,
        [PriceCodes.PatchPanel] = 25m,
        [PriceCodes.LooseTermination] = 0m,
        [PriceCodes.DepositDrops] = 20m,
        [PriceCodes.DepositWhole] = 200m,
    };

    public static IReadOnlyList<OpeningRule> EveryDay() =>
        [.. Enumerable.Range(0, 7).Select(day => new OpeningRule(day, new TimeOnly(8, 0), new TimeOnly(18, 0), 60))];

    public static IReadOnlyList<SnapshotCatalogItem> PriceBook(params string[] without) =>
    [
        .. Prices
            .Where(price => !without.Contains(price.Key))
            .OrderBy(price => price.Key, StringComparer.Ordinal)
            .Select(price => new SnapshotCatalogItem(price.Key, $"{price.Key} item", price.Value, price.Key == PriceCodes.DepositDrops ? 100m : null)),
    ];

    public static SnapshotVehiclePrice Civic(string service = "car-audio") =>
        new(
            "honda",
            "civic",
            service,
            2018,
            2022,
            2.5m,
            true,
            0,
            [new SnapshotVehiclePart("HEAD-UNIT", "Head unit", "Parts", "each", 199.99m, CatalogUnitType.PerUnit, true, 1m)]);

    public static EdgeSnapshot Sample(
        DateTimeOffset? asOf = null,
        IReadOnlyList<DateOnly>? lanBlackouts = null,
        IReadOnlyList<BookedSlot>? lanBooked = null,
        IReadOnlyList<SnapshotCatalogItem>? priceBook = null) =>
        new(
            EdgeSnapshot.CurrentVersion,
            asOf ?? AsOf,
            new SiteSnapshot(EveryDay(), lanBlackouts ?? [], lanBooked ?? [], priceBook ?? PriceBook(), null, [], null),
            new SiteSnapshot(EveryDay(), [], [], [], 62.5m, [Civic()], new Dictionary<string, int> { ["car-audio"] = 90 }));

    // What the edge's own requests to the API see. Set the members to change the answers; every request is recorded.
    public sealed class Backend : IAsyncDisposable
    {
        private readonly FakeApi api;

        private Backend(FakeApi api) => this.api = api;

        public string Url => api.Url;

        public IReadOnlyList<FakeApi.Received> Requests => api.Requests;

        // Only the requests the edge made on its own: the snapshot and the health probe (they have no client address).
        public IReadOnlyList<FakeApi.Received> Background =>
            [.. api.Requests.Where(received => !received.Has("X-Client-IP"))];

        public IReadOnlyList<FakeApi.Received> Forwarded =>
            [.. api.Requests.Where(received => received.Has("X-Client-IP"))];

        public int SnapshotFetches => Background.Count(received => received.Path == "/internal/edge/snapshot");

        public int Probes => Background.Count(received => received.Path == "/healthz");

        // The snapshot text answered (200, application/json) unless Snapshot says otherwise.
        public Func<string>? Text { get; set; }

        public Func<HttpContext, Task>? Snapshot { get; set; }

        public int HealthStatus { get; set; } = 200;

        public string HealthBody { get; set; } = "{\"status\":\"ok\",\"db\":\"ok\"}";

        public Func<HttpContext, Task>? Other { get; set; }

        // Held while a test wants the snapshot request to wait.
        public Task? Gate { get; set; }

        public static async Task<Backend> StartAsync(EdgeSnapshot? snapshot = null)
        {
            Backend? backend = null;
            var api = await FakeApi.StartAsync(async context =>
            {
                var path = context.Request.Path.Value;
                if (path == "/internal/edge/snapshot")
                {
                    if (backend!.Gate is { } gate)
                    {
                        await gate;
                    }

                    if (backend.Snapshot is { } custom)
                    {
                        await custom(context);
                        return;
                    }

                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(backend.Text?.Invoke() ?? (snapshot ?? Sample()).ToJson(), Encoding.UTF8);
                    return;
                }

                if (path == "/healthz")
                {
                    context.Response.StatusCode = backend!.HealthStatus;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(backend.HealthBody);
                    return;
                }

                if (backend!.Other is { } other)
                {
                    await other(context);
                    return;
                }

                context.Response.StatusCode = 204;
            });
            backend = new Backend(api);
            return backend;
        }

        public ValueTask DisposeAsync() => api.DisposeAsync();
    }
}
