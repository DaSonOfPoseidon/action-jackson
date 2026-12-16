using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using ActionJackson.Core;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Offline;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ActionJackson.Edge.Tests;

// The replay: the requests taken in while the PC was down are sent to the API in order once it is back, and one leaves the queue only when
// the API has booked it (a 201) or kept its refusal (a 4xx with X-Refusal-Kept).
public class OfflineReplayerTests
{
    private const string Email = "jane@example.test";

    // A stand-in for the API's replay endpoints: it keeps a receipt for every key it books, as the real one does, and says what it was sent.
    private sealed class ReplayApi
    {
        private readonly ConcurrentDictionary<string, string> receipts = new();

        public ConcurrentQueue<string> Keys { get; } = new();

        public int Booked { get; private set; }

        // What to answer a request with (status, headers, body), by default the API's 201.
        public Func<HttpContext, string, (int Status, string? Header, string Body)>? Answer { get; set; }

        public ReplayApi(Snaps.Backend backend)
        {
            backend.Other = async context =>
            {
                var key = context.Request.Headers["Idempotency-Key"].ToString();
                Keys.Enqueue(key);
                var (status, kept, body) = Answer?.Invoke(context, key) ?? Book(key);
                context.Response.StatusCode = status;
                if (kept is not null)
                {
                    context.Response.Headers["X-Refusal-Kept"] = kept;
                }

                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(body);
            };
        }

        // The API's own idempotency: a key it has booked answers with its receipt and books nothing more.
        public (int, string?, string) Book(string key)
        {
            lock (receipts)
            {
                if (receipts.TryGetValue(key, out var receipt))
                {
                    return (201, null, receipt);
                }

                Booked++;
                var created = $"{{\"reference\":\"{Booked:D8}\",\"status\":\"Scheduled\"}}";
                receipts[key] = created;
                return (201, null, created);
            }
        }
    }

    private static async Task<(QueueRig Rig, ReplayApi Api)> StartAsync(IDictionary<string, string?>? settings = null, DataDir? data = null)
    {
        var backend = await Snaps.Backend.StartAsync();
        var rig = await QueueRig.StartAsync(settings: settings, data: data, api: backend);
        return (rig, new ReplayApi(backend));
    }

    // The API is back: a probe says so (and the breaker is Up).
    private static async Task BringUpAsync(QueueRig rig) => Assert.True(await rig.Host.Health.ProbeAsync(CancellationToken.None));

    private static async Task<long> QueueConsultationAsync(QueueRig rig, string email = Email, Site site = Site.Lan, string? key = null, string? userAgent = "Test/1.0")
    {
        using var response = await rig.Consult(site, email, key, userAgent: userAgent);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return Convert.ToInt64(rig.Rows("email = '" + email + "' AND site = '" + site.Schema() + "'").Last()["id"]);
    }

    private static async Task<long> QueueBookingAsync(QueueRig rig, string email, string quote, string time, Site site = Site.Lan)
    {
        using var response = await rig.Book(site, email, quote: quote, time: time, kind: site == Site.Car ? "car-consult" : "survey");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return Convert.ToInt64(rig.Rows($"quote_number = '{quote}'").Single()["id"]);
    }

    private static Dictionary<string, object?> Row(QueueRig rig, long id) => rig.Rows($"id = {id}").Single();

    [Fact]
    public async Task A_request_is_sent_with_its_stored_bytes_and_the_headers_of_a_replay_and_a_201_finishes_it()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var key = Guid.NewGuid().ToString("D");
        var body = Bodies.Consultation(Site.Lan, Email);
        using var queued = await rig.PostAsync("/api/lan/consultations", body, key, "203.0.113.50", userAgent: "Mozilla/5.0 (Test)");
        var received = rig.Time.GetUtcNow();
        rig.Time.Advance(TimeSpan.FromMinutes(30));
        await BringUpAsync(rig);

        var pass = await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(ReplayPass.Finished, pass);
        var sent = Assert.Single(rig.Api.Forwarded);
        Assert.Equal("POST", sent.Method);
        Assert.Equal("/api/lan/consultations", sent.Path);
        Assert.Equal(body, sent.Body);
        Assert.StartsWith("application/json", sent.Header("Content-Type"));
        Assert.Equal(rig.Host.Key, sent.Header("X-Edge-Key"));
        Assert.Equal("203.0.113.50", sent.Header("X-Client-IP"));
        Assert.Equal("Mozilla/5.0 (Test)", sent.Header("User-Agent"));
        Assert.Equal(key, sent.Header("Idempotency-Key"));
        // The instant the edge received it, in UTC, seven digits and Z (what the API's trust check parses), not the time of the send.
        Assert.Equal(received.UtcDateTime.ToString("yyyy-MM-dd'T'HH':'mm':'ss'.'fffffff'Z'", CultureInfo.InvariantCulture), sent.Header("X-Edge-Replay"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}Z$", sent.Header("X-Edge-Replay")!);
        var row = Assert.Single(rig.Rows());
        Assert.Equal("done", row["state"]);
        Assert.Equal(201L, row["answer_status"]);
        Assert.Null(row["body"]);
        Assert.Null(row["client_ip"]);
        Assert.Null(row["user_agent"]);
        Assert.Equal(QueueStore.Stamp(rig.Time.GetUtcNow()), row["answered_at"]);
        Assert.Null(row["appointment_status"]);
        Assert.Equal(1, api.Booked);
    }

    [Theory]
    [InlineData("lan", "consultation", "/api/lan/consultations")]
    [InlineData("car", "consultation", "/api/car/consultations")]
    [InlineData("lan", "booking", "/api/lan/appointments")]
    [InlineData("car", "booking", "/api/car/appointments")]
    public async Task Each_request_goes_to_its_own_sites_endpoint(string siteName, string kind, string path)
    {
        var (rig, _) = await StartAsync();
        await using var owner = rig;
        BusinessSites.TryParse(siteName, out var site);
        if (kind == "consultation")
        {
            await QueueConsultationAsync(rig, site: site);
        }
        else
        {
            await QueueBookingAsync(rig, Email, "12345678", "09:00", site);
        }

        await BringUpAsync(rig);
        await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(path, Assert.Single(rig.Api.Forwarded).Path);
    }

    [Fact]
    public async Task The_due_requests_are_sent_oldest_first_one_at_a_time()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var keys = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var key = Guid.NewGuid().ToString("D");
            keys.Add(key);
            await QueueConsultationAsync(rig, $"person{i}@example.test", key: key);
        }

        await BringUpAsync(rig);
        await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(keys, api.Keys.ToList());
        Assert.All(rig.Rows(), row => Assert.Equal("done", row["state"]));
    }

    [Theory]
    [InlineData("{\"reference\":\"00000001\",\"status\":\"Scheduled\"}", "Scheduled")]
    [InlineData("{\"status\":\"NeedsReview\"}", "NeedsReview")]
    [InlineData("{\"STATUS\":\"NeedsReview\"}", "Scheduled")]
    [InlineData("{\"status\":\"Cancelled\"}", "Scheduled")]
    [InlineData("{\"status\":5}", "Scheduled")]
    [InlineData("", "Scheduled")]
    [InlineData("not json", "Scheduled")]
    [InlineData("[\"NeedsReview\"]", "Scheduled")]
    [InlineData("\"NeedsReview\"", "Scheduled")]
    [InlineData("{\"status\":\"\\ud800\"}", "Scheduled")]
    [InlineData("{\"\\ud800\":1,\"status\":\"NeedsReview\"}", "NeedsReview")]
    [InlineData("{\"status\":\"NeedsReview\",\"pad\":\"@@@\"}", "Scheduled")]
    public async Task A_bookings_201_says_its_status_and_a_body_that_cannot_be_read_counts_as_scheduled(string answer, string status)
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueBookingAsync(rig, Email, "12345678", "09:00");
        // The oversized case: the status is there but the body is over what is read.
        var text = answer.Replace("@@@", new string('x', 20 * 1024));
        api.Answer = (_, _) => (201, null, text);
        await BringUpAsync(rig);

        await rig.Replayer.RunPassAsync(CancellationToken.None);

        var row = Row(rig, id);
        Assert.Equal("done", row["state"]);
        Assert.Equal(status, row["appointment_status"]);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(413)]
    [InlineData(415)]
    [InlineData(422)]
    [InlineData(429)]
    public async Task A_4xx_with_the_kept_header_is_a_refusal_the_api_saved_and_the_request_is_finished(int status)
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        api.Answer = (_, _) => (status, "true", "{}");
        await BringUpAsync(rig);

        await rig.Replayer.RunPassAsync(CancellationToken.None);

        var row = Row(rig, id);
        Assert.Equal("refused", row["state"]);
        Assert.Equal((long)status, row["answer_status"]);
        Assert.Null(row["body"]);
        Assert.Null(row["client_ip"]);
        Assert.Null(row["user_agent"]);
    }

    [Theory]
    [InlineData(400, null)]
    [InlineData(404, null)]
    [InlineData(409, "false")]
    [InlineData(429, "True ")]
    [InlineData(422, "")]
    [InlineData(500, "true")]
    [InlineData(503, "true")]
    [InlineData(502, null)]
    [InlineData(200, "true")]
    [InlineData(202, "true")]
    [InlineData(204, null)]
    [InlineData(301, "true")]
    [InlineData(302, null)]
    [InlineData(304, null)]
    public async Task Any_other_answer_leaves_the_request_waiting_and_counts_an_attempt(int status, string? kept)
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        api.Answer = (_, _) => (status, kept, "{}");
        await BringUpAsync(rig);

        var pass = await rig.Replayer.RunPassAsync(CancellationToken.None);

        var row = Row(rig, id);
        Assert.Equal(ReplayPass.Finished, pass);
        Assert.Equal("pending", row["state"]);
        Assert.NotNull(row["body"]);
        Assert.Equal(1L, row["attempts"]);
        Assert.Equal(QueueStore.Stamp(rig.Time.GetUtcNow() + TimeSpan.FromMinutes(1)), row["next_attempt_at"]);
    }

    [Fact]
    public async Task Two_kept_headers_are_not_the_header()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        rig.Api.Other = async context =>
        {
            context.Response.StatusCode = 409;
            context.Response.Headers.Append("X-Refusal-Kept", new Microsoft.Extensions.Primitives.StringValues(["true", "true"]));
            await context.Response.WriteAsync("{}");
        };
        await BringUpAsync(rig);

        await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal("pending", Row(rig, id)["state"]);
    }

    [Fact]
    public async Task With_no_connection_the_pass_stops_the_breaker_is_down_and_no_attempt_is_counted()
    {
        var (rig, _) = await StartAsync();
        await using var owner = rig;
        var first = await QueueConsultationAsync(rig, "one@example.test");
        var second = await QueueConsultationAsync(rig, "two@example.test");
        await BringUpAsync(rig);
        await rig.Api.DisposeAsync();

        var pass = await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(ReplayPass.Stopped, pass);
        Assert.True(rig.Host.Health.IsDown);
        foreach (var id in new[] { first, second })
        {
            var row = Row(rig, id);
            Assert.Equal("pending", row["state"]);
            Assert.Equal(0L, row["attempts"]);
            Assert.Equal(row["received_at"], row["next_attempt_at"]);
        }
    }

    [Fact]
    public async Task A_failure_while_the_probe_says_the_api_is_down_stops_the_pass_and_is_not_charged_to_the_request()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var first = await QueueConsultationAsync(rig, "one@example.test");
        var second = await QueueConsultationAsync(rig, "two@example.test");
        await BringUpAsync(rig);
        api.Answer = (_, _) => (503, null, "{}");
        // The API's database went away: its /healthz says so too.
        rig.Api.HealthStatus = 503;

        var pass = await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(ReplayPass.Stopped, pass);
        Assert.True(rig.Host.Health.IsDown);
        Assert.Single(rig.Api.Forwarded);
        Assert.Equal(0L, Row(rig, first)["attempts"]);
        Assert.Equal(0L, Row(rig, second)["attempts"]);
    }

    [Fact]
    public async Task A_request_that_always_gets_a_500_does_not_block_the_ones_after_it()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var bad = await QueueConsultationAsync(rig, "bad@example.test", key: Guid.NewGuid().ToString("D"));
        var badKey = (string)Row(rig, bad)["idempotency_key"]!;
        var good = await QueueConsultationAsync(rig, "good@example.test");
        api.Answer = (_, key) => key == badKey ? (500, null, "{}") : api.Book(key);
        await BringUpAsync(rig);

        var pass = await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(ReplayPass.Finished, pass);
        Assert.Equal("pending", Row(rig, bad)["state"]);
        Assert.Equal(1L, Row(rig, bad)["attempts"]);
        Assert.Equal("done", Row(rig, good)["state"]);

        // It is tried again after its wait, and never given up: a hundred failures later it is still there.
        for (var i = 0; i < 100; i++)
        {
            rig.Time.Advance(TimeSpan.FromMinutes(61));
            await rig.Replayer.RunPassAsync(CancellationToken.None);
        }

        var row = Row(rig, bad);
        Assert.Equal("pending", row["state"]);
        Assert.Equal(101L, row["attempts"]);
        Assert.NotNull(row["body"]);
    }

    [Fact]
    public async Task A_request_is_not_sent_before_its_wait_is_over_and_the_wait_doubles_up_to_an_hour()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        api.Answer = (_, _) => (500, null, "{}");
        await BringUpAsync(rig);
        var waits = new List<int>();

        for (var attempt = 1; attempt <= 9; attempt++)
        {
            await rig.Replayer.RunPassAsync(CancellationToken.None);
            var next = QueueStore.ParseStamp((string)Row(rig, id)["next_attempt_at"]!);
            waits.Add((int)(next - rig.Time.GetUtcNow()).TotalMinutes);

            // A tick before the wait is over sends nothing.
            var sentBefore = rig.Api.Forwarded.Count;
            rig.Time.Advance(next - rig.Time.GetUtcNow() - TimeSpan.FromTicks(1));
            Assert.Equal(ReplayPass.Idle, await rig.Replayer.RunPassAsync(CancellationToken.None));
            Assert.Equal(sentBefore, rig.Api.Forwarded.Count);
            rig.Time.Advance(TimeSpan.FromTicks(1));
        }

        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60, 60], waits);
    }

    [Fact]
    public async Task From_the_fifth_attempt_each_failure_is_an_error_naming_the_row_site_kind_and_status_and_nothing_a_visitor_sent()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var key = Guid.NewGuid().ToString("D");
        var id = await QueueConsultationAsync(rig, "private.person@example.test", key: key);
        api.Answer = (_, _) => (500, null, "{\"detail\":\"boom\"}");
        await BringUpAsync(rig);

        for (var attempt = 1; attempt <= 6; attempt++)
        {
            await rig.Replayer.RunPassAsync(CancellationToken.None);
            rig.Time.Advance(TimeSpan.FromMinutes(61));
        }

        var errors = rig.Host.Logs.Lines.Where(l => l.Level == LogLevel.Error).Select(l => l.Message).ToList();
        Assert.Equal(2, errors.Count);
        Assert.Contains($"Queued request {id} (lan Consultation)", errors[0]);
        Assert.Contains("attempt 5", errors[0]);
        Assert.Contains("attempt 6", errors[1]);
        Assert.Contains("500", errors[0]);
        var everything = string.Join("\n", rig.Host.Logs.Lines.Select(l => l.Message));
        foreach (var secret in new[] { "private.person", "203.0.113", "198.51.100", key, "Jane", "boom", rig.Host.Key, "Test/1.0" })
        {
            Assert.DoesNotContain(secret, everything);
        }
    }

    [Fact]
    public async Task A_send_that_times_out_leaves_the_request_waiting_and_counts_an_attempt_when_the_api_is_up()
    {
        var (rig, api) = await StartAsync(new Dictionary<string, string?> { ["Edge:ApiActivityTimeout"] = "00:00:00.4" });
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        rig.Api.Other = context => Task.Delay(TimeSpan.FromSeconds(5), context.RequestAborted);
        await BringUpAsync(rig);

        var started = System.Diagnostics.Stopwatch.StartNew();
        await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(4), $"took {started.Elapsed}");
        Assert.Equal("pending", Row(rig, id)["state"]);
        Assert.Equal(1L, Row(rig, id)["attempts"]);
        Assert.Equal(0, api.Booked);
    }

    [Fact]
    public async Task A_send_that_stalls_after_its_headers_is_cut_off_at_the_deadline_too()
    {
        var (rig, _) = await StartAsync(new Dictionary<string, string?> { ["Edge:ApiActivityTimeout"] = "00:00:00.5" });
        await using var owner = rig;
        var id = await QueueBookingAsync(rig, Email, "12345678", "09:00");
        rig.Api.Other = async context =>
        {
            context.Response.StatusCode = 201;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"status\":\"NeedsReview\"");
            await context.Response.Body.FlushAsync();
            await Task.Delay(TimeSpan.FromSeconds(5), context.RequestAborted);
        };
        await BringUpAsync(rig);

        var started = System.Diagnostics.Stopwatch.StartNew();
        await rig.Replayer.RunPassAsync(CancellationToken.None);

        // The 201 was the API's answer: the request is done, and the status we could not read counts as Scheduled.
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(4), $"took {started.Elapsed}");
        Assert.Equal("done", Row(rig, id)["state"]);
        Assert.Equal("Scheduled", Row(rig, id)["appointment_status"]);
    }

    // ---- A send is safe to repeat.

    [Fact]
    public async Task An_edge_killed_between_the_apis_201_and_the_update_of_its_row_sends_again_and_gets_the_receipt_not_a_second_booking()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueBookingAsync(rig, Email, "12345678", "09:00");
        await BringUpAsync(rig);
        // What a kill leaves: the API has booked it, and the row was never updated (here the update is refused).
        rig.Sql("CREATE TRIGGER killed BEFORE UPDATE ON queue BEGIN SELECT RAISE(ABORT, 'killed'); END");

        var killed = await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(ReplayPass.Stopped, killed);
        Assert.Equal(1, api.Booked);
        Assert.Equal("pending", Row(rig, id)["state"]);
        rig.Sql("DROP TRIGGER killed");
        rig.Time.Advance(TimeSpan.FromMinutes(61));

        await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal(1, api.Booked);
        Assert.Equal(2, api.Keys.Count);
        Assert.Equal(api.Keys.First(), api.Keys.Last());
        Assert.Equal("done", Row(rig, id)["state"]);
    }

    [Fact]
    public async Task An_edge_restarted_with_requests_waiting_sends_them_from_the_database()
    {
        using var data = new DataDir();
        var backend = await Snaps.Backend.StartAsync();
        var api = new ReplayApi(backend);
        string key;
        await using (var first = await QueueRig.StartAsync(data: data))
        {
            using var queued = await first.Consult(Site.Lan, Email);
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            key = (string)first.Rows().Single()["idempotency_key"]!;
        }

        await using var second = await QueueRig.StartAsync(down: false, data: data, api: backend);
        await second.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal([key], api.Keys.ToArray());
        Assert.Equal("done", second.Rows().Single()["state"]);
        await backend.DisposeAsync();
    }

    [Fact]
    public async Task A_live_request_and_the_replay_with_one_key_are_one_booking()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var key = Guid.NewGuid().ToString("D");
        var body = Bodies.Booking(Email);
        using var queued = await rig.PostAsync("/api/lan/appointments", body, key);
        await BringUpAsync(rig);

        // The visitor's retry goes through the edge, now that the API is up, while the replay sends the same key.
        var live = rig.PostAsync("/api/lan/appointments", body, key);
        var replay = rig.Replayer.RunPassAsync(CancellationToken.None);
        using var response = await live;
        await replay;

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, api.Booked);
        Assert.Equal([key, key], api.Keys.ToArray());
        Assert.Equal("done", rig.Rows().Single()["state"]);
    }

    [Fact]
    public async Task When_the_edges_clock_is_over_five_minutes_ahead_the_apis_refusal_has_no_kept_header_and_the_request_stays()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        rig.Time.Advance(TimeSpan.FromMinutes(20));
        var apiNow = rig.Time.GetUtcNow().AddMinutes(-20);
        // The API trusts X-Edge-Replay only up to five minutes after its own clock; otherwise it is an ordinary request, refused by the
        // limits and the cooldown of one, and nothing of that is kept.
        api.Answer = (context, key) =>
        {
            var at = DateTimeOffset.Parse(context.Request.Headers["X-Edge-Replay"].ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            return at <= apiNow.AddMinutes(5) ? api.Book(key) : (429, null, "{}");
        };
        rig.Time.Advance(TimeSpan.FromMinutes(10));
        // The row was received at the edge's 'now' of before; the API's clock is behind by half an hour.
        var skewed = rig.Time.GetUtcNow();
        rig.Sql($"UPDATE queue SET received_at = '{QueueStore.Stamp(skewed)}'");
        await BringUpAsync(rig);

        await rig.Replayer.RunPassAsync(CancellationToken.None);

        var row = Row(rig, id);
        Assert.Equal("pending", row["state"]);
        Assert.Equal(1L, row["attempts"]);
        Assert.Equal(0, api.Booked);
    }

    [Fact]
    public async Task A_hundred_chars_of_user_agent_and_every_stored_user_agent_can_be_sent()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var agent = "Mozilla/5.0 (X11; caf\u00e9 \u4e2d\u6587 \u0001) " + new string('a', 300);
        var id = await QueueConsultationAsync(rig, userAgent: agent);
        await BringUpAsync(rig);

        await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal("done", Row(rig, id)["state"]);
        Assert.Equal(1, api.Booked);
    }

    [Fact]
    public async Task A_request_whose_user_agent_is_empty_is_sent_without_one()
    {
        var (rig, _) = await StartAsync();
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig, userAgent: "\u00e9\u00e9");
        await BringUpAsync(rig);

        await rig.Replayer.RunPassAsync(CancellationToken.None);

        Assert.Equal("done", Row(rig, id)["state"]);
        Assert.False(rig.Api.Forwarded.Single().Has("User-Agent") && rig.Api.Forwarded.Single().Header("User-Agent")!.Contains('\u00e9'));
    }

    [Fact]
    public async Task Nothing_due_is_an_idle_pass_and_a_request_that_is_not_waiting_is_never_sent()
    {
        var (rig, api) = await StartAsync();
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        rig.Queue.Answer(id, QueueState.Done, rig.Time.GetUtcNow(), 201, null);
        await BringUpAsync(rig);

        Assert.Equal(ReplayPass.Idle, await rig.Replayer.RunPassAsync(CancellationToken.None));
        Assert.Empty(api.Keys);
    }

    [Fact]
    public async Task A_pass_that_sent_something_asks_for_a_fresh_snapshot()
    {
        using var data = new DataDir();
        var backend = await Snaps.Backend.StartAsync();
        _ = new ReplayApi(backend);
        await using var rig = await QueueRig.StartAsync(data: data, api: backend);
        await QueueConsultationAsync(rig);
        await BringUpAsync(rig);
        var before = backend.SnapshotFetches;
        using var loop = new CancellationTokenSource();

        await rig.Replayer.RunPassAsync(CancellationToken.None);
        var fetch = Task.Run(() => rig.Host.Refresher.RunAsync(loop.Token));
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (backend.SnapshotFetches <= before + 1 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await loop.CancelAsync();
        await fetch;
        // The loop fetches once at its start; the pass had already asked for one more.
        Assert.True(backend.SnapshotFetches >= before + 2);
        await backend.DisposeAsync();
    }

    // ---- The loop.

    private static async Task<T> UntilAsync<T>(Func<T> read, Func<T, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var value = read();
        while (!done(value) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
            value = read();
        }

        Assert.True(done(value), "the condition was not met in 20 seconds");
        return value;
    }

    [Fact]
    public async Task The_loop_sends_what_is_waiting_at_start_and_again_every_interval_while_something_is_due()
    {
        var (rig, api) = await StartAsync(new Dictionary<string, string?> { ["Edge:HealthInterval"] = "00:00:10" });
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        await BringUpAsync(rig);
        api.Answer = (_, _) => (500, null, "{}");
        using var stop = new CancellationTokenSource();

        var loop = Task.Run(() => rig.Replayer.RunAsync(stop.Token));
        await UntilAsync(() => api.Keys.Count, count => count >= 1);

        // The failed request waits a minute; a tick before that sends nothing, and a tick after it sends again.
        rig.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(100);
        Assert.Single(api.Keys);
        api.Answer = null;
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await UntilAsync(() => (string)Row(rig, id)["state"]!, state => state == "done");

        await stop.CancelAsync();
        await loop;
    }

    [Fact]
    public async Task The_loop_waits_while_the_breaker_is_down_and_a_probe_that_finds_the_api_up_starts_it_at_once()
    {
        var (rig, api) = await StartAsync(new Dictionary<string, string?> { ["Edge:HealthInterval"] = "00:05:00" });
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        using var stop = new CancellationTokenSource();
        var loop = Task.Run(() => rig.Replayer.RunAsync(stop.Token));
        await Task.Delay(300);
        Assert.Empty(api.Keys);

        // The probe turns the breaker Up: the replay does not wait for its own five minutes.
        await BringUpAsync(rig);
        await UntilAsync(() => (string)Row(rig, id)["state"]!, state => state == "done");

        await stop.CancelAsync();
        await loop;
    }

    [Fact]
    public async Task The_loop_deletes_what_was_answered_more_than_48_hours_ago()
    {
        var (rig, _) = await StartAsync(new Dictionary<string, string?> { ["Edge:HealthInterval"] = "00:00:10" });
        await using var owner = rig;
        var id = await QueueConsultationAsync(rig);
        rig.Queue.Answer(id, QueueState.Done, rig.Time.GetUtcNow(), 201, null);
        using var stop = new CancellationTokenSource();
        var loop = Task.Run(() => rig.Replayer.RunAsync(stop.Token));
        await Task.Delay(100);
        Assert.Single(rig.Rows());

        rig.Time.Advance(TimeSpan.FromHours(48) + TimeSpan.FromSeconds(1));
        await UntilAsync(() => rig.Rows().Count, count => count == 0);

        await stop.CancelAsync();
        await loop;
    }

    [Fact]
    public async Task The_loop_survives_a_database_that_fails_and_goes_on()
    {
        var (rig, _) = await StartAsync(new Dictionary<string, string?> { ["Edge:HealthInterval"] = "00:00:10" });
        await using var owner = rig;
        await QueueConsultationAsync(rig);
        await BringUpAsync(rig);
        rig.Sql("DROP TABLE queue");
        using var stop = new CancellationTokenSource();

        var loop = Task.Run(() => rig.Replayer.RunAsync(stop.Token));
        await UntilAsync(() => rig.Host.Logs.Lines.Count(l => l.Level == LogLevel.Error && l.Message.Contains("replay of the queue failed")), count => count >= 1);

        Assert.False(loop.IsCompleted);
        await stop.CancelAsync();
        await loop;
        Assert.DoesNotContain(rig.Host.Logs.Lines, l => l.Message.Contains("no such table"));
    }

    [Fact]
    public async Task The_worker_runs_the_replay_with_the_other_two_loops_in_a_whole_edge()
    {
        using var data = new DataDir();
        var backend = await Snaps.Backend.StartAsync();
        var api = new ReplayApi(backend);
        string key;
        await using (var first = await QueueRig.StartAsync(data: data))
        {
            using var queued = await first.Consult(Site.Lan, Email);
            key = (string)first.Rows().Single()["idempotency_key"]!;
        }

        // A whole edge, its three loops running, with the API answering: the waiting request is sent without a test driving anything.
        var host = await EdgeHost.StartAsync(
            new WebRoot().WithSites("lan"),
            backend.Url,
            new Dictionary<string, string?> { ["Edge:HealthInterval"] = "00:00:02" },
            data: data,
            background: true);
        try
        {
            await UntilAsync(() => api.Keys.ToArray(), keys => keys.Contains(key));
            var file = Path.Combine(data.Path, EdgeDatabase.FileName);
            await UntilAsync(
                () =>
                {
                    using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Pooling=False");
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = "SELECT state FROM queue";
                    return (string?)command.ExecuteScalar();
                },
                state => state == "done");
        }
        finally
        {
            await host.DisposeAsync();
            await backend.DisposeAsync();
        }
    }
}
