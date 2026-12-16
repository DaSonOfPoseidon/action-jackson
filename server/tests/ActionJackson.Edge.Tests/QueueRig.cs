using System.Net;
using System.Text;
using System.Text.Json;
using ActionJackson.Core;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Offline;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace ActionJackson.Edge.Tests;

// An edge that has the sample snapshot, a clock an hour after it was made (Monday 23 November 2026, 1 pm in Chicago, every weekday open 8
// to 18 on the hour), and an API its breaker says is down: what the intake and the replay tests run on. The edge's own loops are not
// running; a test drives the replay (Replayer.RunPassAsync) and the probe itself.
internal sealed class QueueRig : IAsyncDisposable
{
    public const string Lan = "lan.actionjacksoninstalls.com";
    public const string Car = "car.actionjacksoninstalls.com";

    private int clients;

    public required EdgeHost Host { get; init; }

    public required Snaps.Backend Api { get; init; }

    public required FakeTimeProvider Time { get; init; }

    public QueueStore Queue => Host.Services.GetRequiredService<QueueStore>();

    public OfflineReplayer Replayer => Host.Services.GetRequiredService<OfflineReplayer>();

    public string DatabaseFile => Path.Combine(Host.Data.Path, EdgeDatabase.FileName);

    public static async Task<QueueRig> StartAsync(
        bool down = true,
        bool snapshot = true,
        IDictionary<string, string?>? settings = null,
        DataDir? data = null,
        Snaps.Backend? api = null,
        FakeTimeProvider? time = null)
    {
        time ??= new FakeTimeProvider(Snaps.AsOf.AddHours(1));
        api ??= await Snaps.Backend.StartAsync();
        var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan", "car"), api.Url, settings, time, data);
        if (snapshot)
        {
            await host.Refresher.RefreshAsync(CancellationToken.None);
        }

        if (down)
        {
            host.Health.MarkDown();
        }

        return new QueueRig { Host = host, Api = api, Time = time };
    }

    // A client address of its own for each call, so the limits of one request never touch another.
    public string NewClient() => $"198.51.100.{Interlocked.Increment(ref clients) % 250 + 1}";

    public Task<HttpResponseMessage> PostAsync(
        string path,
        string body,
        string? key = null,
        string? remote = null,
        string type = "application/json",
        string? host = null,
        string? userAgent = null,
        Action<HttpRequestMessage>? configure = null)
    {
        var request = Host.Request(HttpMethod.Post, path, host ?? (path.Contains("/car/", StringComparison.OrdinalIgnoreCase) ? Car : Lan), remote ?? NewClient());
        request.Content = new StringContent(body, Encoding.UTF8, type);
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        if (userAgent is not null)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        configure?.Invoke(request);
        return Host.Client.SendAsync(request);
    }

    public Task<HttpResponseMessage> Consult(Site site, string email, string? key = null, string? remote = null, string? userAgent = null) =>
        PostAsync($"/api/{site.Schema()}/consultations", Bodies.Consultation(site, email), key, remote, userAgent: userAgent);

    public Task<HttpResponseMessage> Book(
        Site site,
        string email,
        string quote = "12345678",
        string kind = "survey",
        string date = "2026-11-24",
        string time = "09:00",
        string? key = null,
        string? remote = null) =>
        PostAsync($"/api/{site.Schema()}/appointments", Bodies.Booking(email, quote, kind, date, time), key, remote);

    public List<Dictionary<string, object?>> Rows(string where = "1 = 1")
    {
        using var connection = new SqliteConnection($"Data Source={DatabaseFile};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM queue WHERE {where} ORDER BY id";
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(i => reader.GetName(i), i => reader.IsDBNull(i) ? null : reader.GetValue(i)));
        }

        return rows;
    }

    public void Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={DatabaseFile};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await Api.DisposeAsync();
    }

    public static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}

// Valid request bodies, the way the pages send them.
internal static class Bodies
{
    public static string Consultation(Site site, string email) => site == Site.Car
        ? $$"""
            {
              "customer": { "name": "Jane O'Neil", "email": "{{email}}", "phone": "(555) 123-4567" },
              "vehicle": { "year": 2019, "make": "Ford", "model": "F-150", "trim": "XLT" },
              "interestedServices": ["car-audio", "remote-start"],
              "message": "Two subs in the back seat"
            }
            """
        : $$"""
            {
              "customer": { "name": "Jane O'Neil", "email": "{{email}}", "phone": "(555) 123-4567" },
              "property": { "squareFootage": "1,500-2,500", "isp": "Cox", "currentIssues": ["Weak WiFi", "Dead zones"] },
              "interestedServices": ["networking", "cameras"],
              "interestedPackage": "foundation"
            }
            """;

    public static string Booking(string email, string quote = "12345678", string kind = "survey", string date = "2026-11-24", string time = "09:00") =>
        $$"""{ "quoteNumber": "{{quote}}", "email": "{{email}}", "kind": "{{kind}}", "date": "{{date}}", "time": "{{time}}" }""";
}
