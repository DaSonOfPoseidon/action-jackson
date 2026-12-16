using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Http;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Offline;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ActionJackson.Edge.Tests;

// The edge takes a consultation request or a booking in while the PC is down, and tells the visitor "received" only for one that is on disk.
public class OfflineIntakeTests
{
    private const string Lan = QueueRig.Lan;
    private const string Car = QueueRig.Car;
    private const string Email = "jane@example.test";

    public static TheoryData<Site> Sites => new() { Site.Lan, Site.Car };

    private static string Single(HttpResponseMessage response, string name) => Assert.Single(response.Headers.GetValues(name));

    // The answer of a request the edge took in: 202, one X-Queued: true, never cached.
    private static void AssertQueued(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("true", Single(response, "X-Queued"));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    // A refusal the edge makes itself: the status, one X-Queued: false, never cached, a problem document.
    private static async Task<JsonElement> AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("false", Single(response, "X-Queued"));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.False(response.Headers.Contains("X-Refusal-Kept"));
        return await QueueRig.JsonOf(response);
    }

    [Theory]
    [MemberData(nameof(Sites))]
    public async Task A_consultation_is_taken_in_and_is_on_disk_before_the_202(Site site)
    {
        await using var rig = await QueueRig.StartAsync();
        var key = Guid.NewGuid().ToString("D");
        var body = Bodies.Consultation(site, "  Jane@Example.TEST ");

        using var response = await rig.PostAsync($"/api/{site.Schema()}/consultations", body, key, "203.0.113.50", userAgent: "Mozilla/5.0 (Test)");

        AssertQueued(response);
        Assert.Equal("{\"queued\":true}", await response.Content.ReadAsStringAsync());
        var row = Assert.Single(rig.Rows());
        Assert.Equal(key, row["idempotency_key"]);
        Assert.Equal(site.Schema(), row["site"]);
        Assert.Equal("consultation", row["kind"]);
        Assert.Equal("pending", row["state"]);
        Assert.Equal(body, Encoding.UTF8.GetString((byte[])row["body"]!));
        Assert.Equal("jane@example.test", row["email"]);
        Assert.Equal("203.0.113.50", row["client_ip"]);
        Assert.Equal("Mozilla/5.0 (Test)", row["user_agent"]);
        Assert.Equal(IdempotencyKeys.Hash(IdempotencyKeys.ConsultationEndpoint(site), Encoding.UTF8.GetBytes(body)), row["request_hash"]);
        Assert.Equal(QueueStore.Stamp(rig.Time.GetUtcNow()), row["received_at"]);
        Assert.Empty(rig.Api.Forwarded);
    }

    [Theory]
    [InlineData("lan", "survey", "09:00", "2026-11-24T15:00:00Z", "2026-11-24T17:00:00Z")]
    [InlineData("lan", "whole-home-install", "08:00", "2026-11-24T14:00:00Z", "2026-11-25T02:00:00Z")]
    [InlineData("car", "car-consult", "10:00", "2026-11-24T16:00:00Z", "2026-11-24T17:00:00Z")]
    public async Task A_booking_is_taken_in_and_the_answer_names_the_kind_and_the_times_in_utc(string siteName, string kind, string time, string starts, string ends)
    {
        await using var rig = await QueueRig.StartAsync();
        BusinessSites.TryParse(siteName, out var site);

        using var response = await rig.Book(site, Email, kind: kind, time: time);

        AssertQueued(response);
        var answer = await QueueRig.JsonOf(response);
        Assert.Equal(["queued", "kind", "startsAt", "endsAt"], answer.EnumerateObject().Select(p => p.Name));
        Assert.True(answer.GetProperty("queued").GetBoolean());
        Assert.Equal(kind, answer.GetProperty("kind").GetString());
        Assert.Equal(starts, answer.GetProperty("startsAt").GetString());
        Assert.Equal(ends, answer.GetProperty("endsAt").GetString());
        var row = Assert.Single(rig.Rows());
        Assert.Equal("booking", row["kind"]);
        Assert.Equal("12345678", row["quote_number"]);
        Assert.Equal(kind, row["appointment_kind"]);
        Assert.Equal(QueueStore.Stamp(DateTimeOffset.Parse(starts)), row["starts_at"]);
        Assert.Equal(QueueStore.Stamp(DateTimeOffset.Parse(ends)), row["ends_at"]);
    }

    [Fact]
    public async Task A_request_with_no_key_gets_a_new_uuid_and_a_key_is_kept_in_lower_case()
    {
        await using var rig = await QueueRig.StartAsync();

        using var first = await rig.Consult(Site.Lan, "one@example.test");
        using var second = await rig.Consult(Site.Lan, "two@example.test", key: "0F8FAD5B-D9CB-469F-A165-70867728950E");

        AssertQueued(first);
        AssertQueued(second);
        var keys = rig.Rows().Select(row => (string)row["idempotency_key"]!).ToList();
        Assert.True(Guid.TryParseExact(keys[0], "D", out _));
        Assert.Equal("0f8fad5b-d9cb-469f-a165-70867728950e", keys[1]);
    }

    [Theory]
    [InlineData("not-a-uuid")]
    [InlineData(" ")]
    [InlineData("{0f8fad5b-d9cb-469f-a165-70867728950e}")]
    [InlineData("0f8fad5bd9cb469fa16570867728950e")]
    public async Task A_bad_key_is_the_apis_400_and_nothing_is_queued(string key)
    {
        await using var rig = await QueueRig.StartAsync();

        using var response = await rig.Consult(Site.Lan, Email, key: key);

        var problem = await AssertRefusedAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal([IdempotencyKeys.BadKeyMessage], problem.GetProperty("errors").GetProperty("Idempotency-Key").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(rig.Rows());
    }

    [Fact]
    public async Task Two_keys_in_one_request_are_the_apis_400_too()
    {
        await using var rig = await QueueRig.StartAsync();

        using var response = await rig.PostAsync(
            "/api/lan/consultations",
            Bodies.Consultation(Site.Lan, Email),
            configure: request =>
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString("D"));
                request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString("D"));
            });

        await AssertRefusedAsync(response, HttpStatusCode.BadRequest);
        Assert.Empty(rig.Rows());
    }

    [Theory]
    [MemberData(nameof(Sites))]
    public async Task The_same_request_again_is_the_same_202_and_one_row(Site site)
    {
        await using var rig = await QueueRig.StartAsync();
        var key = Guid.NewGuid().ToString("D");
        var body = Bodies.Booking(Email, kind: site == Site.Car ? "car-consult" : "survey");
        var path = $"/api/{site.Schema()}/appointments";

        using var first = await rig.PostAsync(path, body, key);
        using var again = await rig.PostAsync(path, body, key);

        AssertQueued(again);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await again.Content.ReadAsStringAsync());
        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task A_key_used_for_another_body_site_or_endpoint_is_the_apis_422()
    {
        await using var rig = await QueueRig.StartAsync();
        var key = Guid.NewGuid().ToString("D");
        using var first = await rig.Consult(Site.Lan, Email, key: key);

        using var otherBody = await rig.Consult(Site.Lan, "other@example.test", key: key);
        using var otherSite = await rig.PostAsync("/api/car/consultations", Bodies.Consultation(Site.Car, Email), key);
        using var otherEndpoint = await rig.PostAsync("/api/lan/appointments", Bodies.Booking(Email), key);

        foreach (var response in new[] { otherBody, otherSite, otherEndpoint })
        {
            var problem = await AssertRefusedAsync(response, HttpStatusCode.UnprocessableEntity);
            Assert.Equal(IdempotencyKeys.DifferentRequestMessage, problem.GetProperty("detail").GetString());
        }

        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task A_retry_of_a_request_that_was_sent_is_still_the_same_202_until_its_row_is_deleted()
    {
        await using var rig = await QueueRig.StartAsync();
        var key = Guid.NewGuid().ToString("D");
        var path = "/api/lan/appointments";
        var body = Bodies.Booking(Email);
        using var first = await rig.PostAsync(path, body, key);
        var id = Convert.ToInt64(rig.Rows()[0]["id"]);
        rig.Queue.Answer(id, QueueState.Done, rig.Time.GetUtcNow(), 201, "Scheduled");

        using var late = await rig.PostAsync(path, body, key);

        // The body is gone from the row; the hash is what the retry is compared with, and the start and end are still there.
        AssertQueued(late);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await late.Content.ReadAsStringAsync());
        using var other = await rig.PostAsync(path, Bodies.Booking("x@example.test"), key);
        await AssertRefusedAsync(other, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_retry_that_would_now_be_refused_by_a_rule_is_still_answered_as_a_retry()
    {
        await using var rig = await QueueRig.StartAsync();
        var key = Guid.NewGuid().ToString("D");
        using var first = await rig.Consult(Site.Lan, Email, key: key);

        // The cooldown would refuse this request as a new one: with its key it is the first answer again.
        using var retry = await rig.Consult(Site.Lan, Email, key: key);

        AssertQueued(retry);
        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task Requests_that_arrive_together_with_one_key_make_one_row_and_every_one_a_202()
    {
        await using var rig = await QueueRig.StartAsync();
        var key = Guid.NewGuid().ToString("D");

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => rig.Consult(Site.Lan, Email, key: key, remote: rig.NewClient())));

        foreach (var response in responses)
        {
            AssertQueued(response);
        }

        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task A_refused_body_is_the_apis_413_415_and_400_and_a_valid_body_that_fails_the_validator_is_the_400_on_its_fields()
    {
        await using var rig = await QueueRig.StartAsync();

        using var notJson = await rig.PostAsync("/api/lan/consultations", "x", type: "text/plain");
        using var broken = await rig.PostAsync("/api/lan/consultations", "{");
        using var empty = await rig.PostAsync("/api/lan/appointments", "{}");
        using var big = await rig.PostAsync("/api/lan/consultations", "{\"pad\":\"" + new string('x', 33 * 1024) + "\"}");

        await AssertRefusedAsync(notJson, HttpStatusCode.UnsupportedMediaType);
        await AssertRefusedAsync(broken, HttpStatusCode.BadRequest);
        var fields = await AssertRefusedAsync(empty, HttpStatusCode.BadRequest);
        Assert.True(fields.GetProperty("errors").TryGetProperty("quoteNumber", out _));
        await AssertRefusedAsync(big, HttpStatusCode.RequestEntityTooLarge);
        Assert.Empty(rig.Rows());
    }

    public static TheoryData<string, string, string?> Refusals() => new()
    {
        { "/api/lan/consultations", "{}", null },
        { "/api/car/consultations", "{}", null },
        { "/api/lan/appointments", "{}", null },
        { "/api/car/appointments", "{\"quoteNumber\":\"1\",\"kind\":\"survey\"}", null },
        { "/api/lan/consultations", "{", null },
        { "/api/lan/appointments", "[]", null },
        { "/api/car/consultations", "{\"customer\":5}", null },
        { "/api/lan/consultations", "x", "text/plain" },
        { "/api/car/appointments", "{\"pad\":\"" + new string('x', 33 * 1024) + "\"}", null },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_refusal_of_the_body_or_the_validator_is_the_status_and_document_of_the_api(string path, string body, string? type)
    {
        using var api = new ApiParityHost();
        await using var rig = await QueueRig.StartAsync();

        var expected = api.Request(HttpMethod.Post, path);
        expected.Content = new StringContent(body, Encoding.UTF8, type ?? "application/json");
        using var fromApi = await api.Client.SendAsync(expected);
        using var fromEdge = await rig.PostAsync(path, body, type: type ?? "application/json");

        Assert.True((int)fromApi.StatusCode is >= 400 and < 500, $"the API answered {(int)fromApi.StatusCode}");
        Assert.Equal(fromApi.StatusCode, fromEdge.StatusCode);
        Assert.Equal(fromApi.Content.Headers.ContentType?.ToString(), fromEdge.Content.Headers.ContentType?.ToString());
        AssertSameDocument(await fromApi.Content.ReadAsStringAsync(), await fromEdge.Content.ReadAsStringAsync());
        Assert.Equal("false", Single(fromEdge, "X-Queued"));
    }

    [Theory]
    [InlineData("/api/lan/consultations", 3)]
    [InlineData("/api/car/appointments", 5)]
    public async Task The_429_document_is_the_apis(string path, int permits)
    {
        using var api = new ApiParityHost();
        await using var rig = await QueueRig.StartAsync();
        HttpResponseMessage? fromApi = null;
        HttpResponseMessage? fromEdge = null;
        for (var i = 0; i <= permits; i++)
        {
            fromApi?.Dispose();
            fromEdge?.Dispose();
            var request = api.Request(HttpMethod.Post, path);
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            fromApi = await api.Client.SendAsync(request);
            fromEdge = await rig.PostAsync(path, "{}", remote: "203.0.113.99");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, fromApi!.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, fromEdge!.StatusCode);
        Assert.Equal(fromApi.Content.Headers.ContentType?.ToString(), fromEdge.Content.Headers.ContentType?.ToString());
        AssertSameDocument(await fromApi.Content.ReadAsStringAsync(), await fromEdge.Content.ReadAsStringAsync());
        Assert.True(fromApi.Headers.Contains("Retry-After"));
        Assert.True(fromEdge.Headers.Contains("Retry-After"));
    }

    // The same document, `traceId` included: each side carries one (the request's own, so the values differ), every other member is equal.
    private static void AssertSameDocument(string api, string edge)
    {
        var fromApi = JsonNode.Parse(api)!.AsObject();
        var fromEdge = JsonNode.Parse(edge)!.AsObject();
        Assert.False(string.IsNullOrEmpty(fromApi["traceId"]?.GetValue<string>()), "the API's document has a traceId");
        Assert.False(string.IsNullOrEmpty(fromEdge["traceId"]?.GetValue<string>()), "the edge's document has a traceId");
        fromApi.Remove("traceId");
        fromEdge.Remove("traceId");
        Assert.Equal(fromApi.ToJsonString(), fromEdge.ToJsonString());
    }

    [Theory]
    [InlineData("POST", "/api/lan/consultations", "consultation", true)]
    [InlineData("POST", "/api/LAN/Consultations", "consultation", true)]
    [InlineData("POST", "/api/lan/consultations/", "consultation", true)]
    [InlineData("POST", "/api/car/appointments/", "booking", true)]
    [InlineData("POST", "/api/lan/consultations//", "consultation", false)]
    [InlineData("POST", "/api/lan/consultations/x", "consultation", false)]
    [InlineData("POST", "/api/main/consultations", "consultation", false)]
    [InlineData("POST", "/api/lan/quotes", "consultation", false)]
    [InlineData("POST", "/api/car/appointments/length", "booking", false)]
    [InlineData("POST", "/api/lan/quotes/calculate", "consultation", false)]
    [InlineData("GET", "/api/lan/consultations", "consultation", false)]
    [InlineData("PUT", "/api/lan/appointments", "booking", false)]
    public void Only_the_four_posts_are_matched(string method, string path, string kind, bool matched)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;

        var write = OfflineIntake.Match(context.Request);

        Assert.Equal(matched, write is not null);
        if (matched)
        {
            Assert.Equal(kind == "consultation" ? QueuedKind.Consultation : QueuedKind.Booking, write!.Value.Kind);
        }
    }

    [Fact]
    public async Task The_four_posts_are_what_the_apis_routing_sends_to_a_consultation_or_a_booking()
    {
        // The edge may match fewer paths than the API routes (they are forwarded as before), never one the API does not.
        using var api = new ApiParityHost();
        foreach (var path in new[] { "/api/lan/consultations", "/api/LAN/CONSULTATIONS", "/api/car/consultations/", "/api/lan/appointments", "/api/car/APPOINTMENTS/" })
        {
            var request = api.Request(HttpMethod.Post, path);
            request.Content = new StringContent("x", Encoding.UTF8, "text/plain");
            using var reached = await api.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, reached.StatusCode);
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = path;
            Assert.NotNull(OfflineIntake.Match(context.Request));
        }
    }

    // ---- The rules of the queue.

    [Fact]
    public async Task A_second_consultation_of_one_email_within_ten_minutes_is_the_cooldown_429_and_a_later_one_is_taken()
    {
        await using var rig = await QueueRig.StartAsync();
        using var first = await rig.Consult(Site.Lan, "Jane@Example.test");

        rig.Time.Advance(PublicRefusals.ConsultationCooldown - TimeSpan.FromSeconds(1));
        using var soon = await rig.Consult(Site.Lan, " jane@example.TEST ");
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        using var later = await rig.Consult(Site.Lan, "jane@example.test");

        var problem = await AssertRefusedAsync(soon, HttpStatusCode.TooManyRequests);
        Assert.Equal(PublicRefusals.CooldownMessage, problem.GetProperty("detail").GetString());
        AssertQueued(later);
        Assert.Equal(2, rig.Rows().Count);
    }

    [Fact]
    public async Task The_cooldown_counts_a_sent_request_and_not_a_refused_one_and_not_another_email_or_site()
    {
        await using var rig = await QueueRig.StartAsync();
        using var lan = await rig.Consult(Site.Lan, Email);
        var id = Convert.ToInt64(rig.Rows()[0]["id"]);

        rig.Queue.Answer(id, QueueState.Done, rig.Time.GetUtcNow(), 201, null);
        using var sent = await rig.Consult(Site.Lan, Email);
        using var otherSite = await rig.Consult(Site.Car, Email);
        using var otherEmail = await rig.Consult(Site.Lan, "other@example.test");

        await AssertRefusedAsync(sent, HttpStatusCode.TooManyRequests);
        AssertQueued(otherSite);
        AssertQueued(otherEmail);

        // A refused one made no consultation at the API: it is not a cooldown.
        var carId = Convert.ToInt64(rig.Rows("site = 'car'")[0]["id"]);
        rig.Queue.Answer(carId, QueueState.Refused, rig.Time.GetUtcNow(), 400, null);
        using var again = await rig.Consult(Site.Car, Email);
        AssertQueued(again);
    }

    [Fact]
    public async Task A_booking_while_an_unsent_one_of_the_email_waits_is_the_24_hour_429_however_old_it_is()
    {
        await using var rig = await QueueRig.StartAsync();
        using var first = await rig.Book(Site.Lan, Email, quote: "11111111", time: "09:00");
        rig.Time.Advance(TimeSpan.FromDays(3));

        using var second = await rig.Book(Site.Lan, Email, quote: "22222222", date: "2026-11-27", time: "11:00");

        var problem = await AssertRefusedAsync(second, HttpStatusCode.TooManyRequests);
        Assert.Equal(PublicRefusals.BookingIntervalMessage, problem.GetProperty("detail").GetString());
        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task A_booked_one_counts_for_24_hours_from_its_receipt_a_review_too_and_a_refused_one_not_at_all()
    {
        await using var rig = await QueueRig.StartAsync();
        using var first = await rig.Book(Site.Lan, Email, quote: "11111111", time: "09:00");
        var id = Convert.ToInt64(rig.Rows()[0]["id"]);
        rig.Queue.Answer(id, QueueState.Done, rig.Time.GetUtcNow(), 201, "NeedsReview");

        rig.Time.Advance(PublicRefusals.BookingInterval - TimeSpan.FromSeconds(1));
        using var within = await rig.Book(Site.Lan, Email, quote: "22222222", date: "2026-11-27", time: "11:00");
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        using var after = await rig.Book(Site.Lan, Email, quote: "22222222", date: "2026-11-27", time: "11:00");

        await AssertRefusedAsync(within, HttpStatusCode.TooManyRequests);
        AssertQueued(after);

        var second = Convert.ToInt64(rig.Rows("quote_number = '22222222'")[0]["id"]);
        rig.Queue.Answer(second, QueueState.Refused, rig.Time.GetUtcNow(), 404, null);
        using var third = await rig.Book(Site.Lan, Email, quote: "33333333", date: "2026-11-28", time: "11:00");
        AssertQueued(third);
    }

    [Fact]
    public async Task A_second_unsent_booking_for_one_quote_is_the_quote_booked_409()
    {
        await using var rig = await QueueRig.StartAsync();
        using var first = await rig.Book(Site.Lan, "one@example.test", quote: "11111111", time: "09:00");

        using var second = await rig.Book(Site.Lan, "two@example.test", quote: "11111111", time: "11:00");

        var problem = await AssertRefusedAsync(second, HttpStatusCode.Conflict);
        Assert.Equal(PublicRefusals.QuoteBookedMessage, problem.GetProperty("detail").GetString());
        Assert.Single(rig.Rows());
    }

    [Theory]
    [InlineData("2026-11-23", "08:00", "date", "Choose a date and time that are still ahead.")]
    [InlineData("2026-11-23", "13:00", "date", "Choose a date and time that are still ahead.")]
    [InlineData("2027-03-01", "09:00", "date", "Appointments can be booked up to 90 days ahead.")]
    [InlineData("2026-11-24", "07:00", "time", "We have no appointments at that time.")]
    [InlineData("2026-11-24", "09:30", "time", "We have no appointments at that time.")]
    public async Task A_time_that_is_not_open_is_the_400_the_api_gives_by_the_edges_clock(string date, string time, string field, string message)
    {
        await using var rig = await QueueRig.StartAsync();

        using var response = await rig.Book(Site.Lan, Email, date: date, time: time);

        var problem = await AssertRefusedAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal([message], problem.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(rig.Rows());
    }

    // The ends of the calendar, and the times of their days that overflow when a length or the offset is added: the answer is the 400 on the
    // date (a request outside the window), never a 500 from arithmetic done before the date is checked (docs/pitfalls.md).
    [Theory]
    [InlineData("0001-01-01", "00:00", "survey", "Choose a date and time that are still ahead.")]
    [InlineData("0001-01-01", "23:59", "whole-home-install", "Choose a date and time that are still ahead.")]
    [InlineData("9999-12-30", "23:59", "whole-home-install", "Appointments can be booked up to 90 days ahead.")]
    [InlineData("9999-12-31", "00:00", "survey", "Appointments can be booked up to 90 days ahead.")]
    [InlineData("9999-12-31", "12:00", "whole-home-install", "Appointments can be booked up to 90 days ahead.")]
    [InlineData("9999-12-31", "23:59", "whole-home-install", "Appointments can be booked up to 90 days ahead.")]
    [InlineData("9999-12-31", "23:59", "survey", "Appointments can be booked up to 90 days ahead.")]
    public async Task A_date_at_the_ends_of_the_calendar_is_the_400_on_the_date_and_never_a_500(string date, string time, string kind, string message)
    {
        await using var rig = await QueueRig.StartAsync();

        using var response = await rig.Book(Site.Lan, Email, kind: kind, date: date, time: time);

        var problem = await AssertRefusedAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal([message], problem.GetProperty("errors").GetProperty("date").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(rig.Rows());
    }

    [Fact]
    public async Task A_date_at_the_end_of_the_calendar_is_refused_after_the_quote_and_the_24_hour_rules_as_the_api_orders_them()
    {
        await using var rig = await QueueRig.StartAsync();
        using var first = await rig.Book(Site.Lan, Email, quote: "11111111", time: "09:00");

        using var sameQuote = await rig.Book(Site.Lan, "other@example.test", quote: "11111111", kind: "whole-home-install", date: "9999-12-31", time: "23:59");
        using var sameEmail = await rig.Book(Site.Lan, Email, quote: "22222222", kind: "whole-home-install", date: "9999-12-31", time: "23:59");

        AssertQueued(first);
        Assert.Equal(PublicRefusals.QuoteBookedMessage, (await AssertRefusedAsync(sameQuote, HttpStatusCode.Conflict)).GetProperty("detail").GetString());
        Assert.Equal(PublicRefusals.BookingIntervalMessage, (await AssertRefusedAsync(sameEmail, HttpStatusCode.TooManyRequests)).GetProperty("detail").GetString());
        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task A_blackout_date_in_the_snapshot_is_the_400_on_the_date()
    {
        var snapshot = Snaps.Sample(lanBlackouts: [new DateOnly(2026, 11, 24)]);
        await using var api = await Snaps.Backend.StartAsync(snapshot);
        await using var rig = await QueueRig.StartAsync(api: api);

        using var response = await rig.Book(Site.Lan, Email);

        var problem = await AssertRefusedAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("We have no appointments on that date.", problem.GetProperty("errors").GetProperty("date")[0].GetString());
    }

    [Fact]
    public async Task A_time_the_snapshot_holds_is_the_409_and_so_is_one_a_queued_booking_holds()
    {
        var start = BusinessTime.ToInstant(new DateOnly(2026, 11, 24), new TimeOnly(9, 0));
        var snapshot = Snaps.Sample(lanBooked: [new BookedSlot(start, start.AddHours(2), "survey")]);
        await using var api = await Snaps.Backend.StartAsync(snapshot);
        await using var rig = await QueueRig.StartAsync(api: api);

        using var held = await rig.Book(Site.Lan, "one@example.test", quote: "11111111", time: "10:00");
        using var free = await rig.Book(Site.Lan, "two@example.test", quote: "22222222", time: "11:00");
        using var queued = await rig.Book(Site.Lan, "three@example.test", quote: "33333333", time: "11:00");
        using var overlap = await rig.Book(Site.Lan, "four@example.test", quote: "44444444", time: "12:00");
        using var after = await rig.Book(Site.Lan, "five@example.test", quote: "55555555", time: "13:00");

        var problem = await AssertRefusedAsync(held, HttpStatusCode.Conflict);
        Assert.Equal(PublicRefusals.TimeTakenMessage, problem.GetProperty("detail").GetString());
        AssertQueued(free);
        await AssertRefusedAsync(queued, HttpStatusCode.Conflict);
        await AssertRefusedAsync(overlap, HttpStatusCode.Conflict);
        AssertQueued(after);
        Assert.Equal(2, rig.Rows().Count);
    }

    [Fact]
    public async Task A_whole_home_install_that_is_queued_holds_the_day_for_every_other_kind()
    {
        await using var rig = await QueueRig.StartAsync();
        using var wholeHome = await rig.Book(Site.Lan, "one@example.test", quote: "11111111", kind: "whole-home-install", time: "08:00");

        using var survey = await rig.Book(Site.Lan, "two@example.test", quote: "22222222", kind: "survey", time: "09:00");

        AssertQueued(wholeHome);
        await AssertRefusedAsync(survey, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Eight_bookings_of_one_time_that_arrive_together_get_exactly_one_202()
    {
        await using var rig = await QueueRig.StartAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            rig.Book(Site.Lan, $"person{i}@example.test", quote: $"{i + 1:D8}", time: "09:00")));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task Eight_consultations_of_one_email_that_arrive_together_get_exactly_one_202()
    {
        await using var rig = await QueueRig.StartAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => rig.Consult(Site.Lan, Email)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task What_lan_queued_has_no_effect_on_car_and_the_other_way_round()
    {
        await using var rig = await QueueRig.StartAsync();
        using var lanBooking = await rig.Book(Site.Lan, Email, quote: "11111111", time: "10:00");

        // Same email, same quote number and the same hour on the other site: not the 24 hours, not the quote, not a clash.
        using var carBooking = await rig.Book(Site.Car, Email, quote: "11111111", kind: "car-consult", time: "10:00");
        using var carAgain = await rig.Book(Site.Car, "other@example.test", quote: "22222222", kind: "car-consult", time: "10:00");
        using var lanAgain = await rig.Book(Site.Lan, "third@example.test", quote: "33333333", time: "10:00");

        AssertQueued(carBooking);
        await AssertRefusedAsync(carAgain, HttpStatusCode.Conflict);
        await AssertRefusedAsync(lanAgain, HttpStatusCode.Conflict);
        Assert.Equal(2, rig.Rows().Count);
    }

    // ---- What is not queued: the 503 stays.

    // The API is really down (nothing listens), so what the intake does not take falls through to the 503.
    private static async Task AssertNotQueuedAsync(HttpResponseMessage response, QueueRig rig)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("30", Single(response, "Retry-After"));
        Assert.False(response.Headers.Contains("X-Queued"));
        var problem = await QueueRig.JsonOf(response);
        Assert.Equal("The service is offline right now. Please try again later.", problem.GetProperty("detail").GetString());
        Assert.Empty(rig.Rows());
    }

    [Fact]
    public async Task A_car_install_is_not_queued_because_its_length_needs_its_quote_and_a_lan_one_is_the_400_it_was()
    {
        await using var rig = await QueueRig.StartAsync();
        await rig.Api.DisposeAsync();

        using var car = await rig.Book(Site.Car, Email, kind: "car-install");
        using var lan = await rig.Book(Site.Lan, Email, kind: "car-install");

        await AssertNotQueuedAsync(car, rig);
        var problem = await AssertRefusedAsync(lan, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("kind", out _));
    }

    [Fact]
    public async Task A_quote_and_every_other_write_is_still_the_503()
    {
        await using var rig = await QueueRig.StartAsync();
        await rig.Api.DisposeAsync();
        var quote = "{\"kind\":\"drops-only\"}";

        using var lanQuote = await rig.PostAsync("/api/lan/quotes", quote);
        using var carQuote = await rig.PostAsync("/api/car/quotes", quote);
        using var admin = await rig.PostAsync("/api/admin/sign-in", "{}");
        using var length = await rig.PostAsync("/api/car/appointments/length", "{}");

        foreach (var response in new[] { lanQuote, carQuote, admin, length })
        {
            await AssertNotQueuedAsync(response, rig);
        }
    }

    [Fact]
    public async Task A_booking_with_no_snapshot_is_the_503_and_a_consultation_does_not_need_one()
    {
        await using var rig = await QueueRig.StartAsync(snapshot: false);
        await rig.Api.DisposeAsync();

        using var booking = await rig.Book(Site.Lan, Email);
        using var consultation = await rig.Consult(Site.Lan, Email);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, booking.StatusCode);
        AssertQueued(consultation);
        Assert.Equal("consultation", Assert.Single(rig.Rows())["kind"]);
    }

    [Fact]
    public async Task A_booking_with_a_snapshot_older_than_the_longest_age_is_the_503()
    {
        await using var rig = await QueueRig.StartAsync(settings: new Dictionary<string, string?> { ["Edge:SnapshotMaxAge"] = "1.00:00:00" });
        await rig.Api.DisposeAsync();
        rig.Time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromHours(1));

        using var booking = await rig.Book(Site.Lan, Email, date: "2026-11-25");

        await AssertNotQueuedAsync(booking, rig);
    }

    [Fact]
    public async Task With_no_database_nothing_is_queued_and_nothing_is_told_received()
    {
        using var data = new DataDir();
        File.WriteAllText(Path.Combine(data.Path, EdgeDatabase.FileName), new string('x', 4096));
        await using var rig = await QueueRig.StartAsync(data: data);
        await rig.Api.DisposeAsync();

        using var consultation = await rig.Consult(Site.Lan, Email);
        using var booking = await rig.Book(Site.Lan, Email);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, consultation.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, booking.StatusCode);
        Assert.False(consultation.Headers.Contains("X-Queued"));
    }

    [Fact]
    public async Task An_insert_that_fails_is_the_503_with_no_row_and_the_log_has_the_type_only()
    {
        await using var rig = await QueueRig.StartAsync();
        await rig.Api.DisposeAsync();
        rig.Sql("CREATE TRIGGER disk_full BEFORE INSERT ON queue BEGIN SELECT RAISE(ABORT, 'database or disk is full'); END");

        using var response = await rig.Consult(Site.Lan, Email);

        await AssertNotQueuedAsync(response, rig);
        var line = Assert.Single(rig.Host.Logs.Lines, l => l.Level == LogLevel.Error);
        Assert.Contains("SqliteException", line.Message);
        Assert.DoesNotContain(Email, line.Message);
        Assert.DoesNotContain("disk is full", line.Message);
    }

    [Fact]
    public async Task A_read_that_fails_is_the_503_too_and_never_a_202()
    {
        await using var rig = await QueueRig.StartAsync();
        await rig.Api.DisposeAsync();
        rig.Sql("DROP TABLE queue");

        using var response = await rig.Consult(Site.Lan, Email);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(response.Headers.Contains("X-Queued"));
    }

    [Theory]
    [InlineData(499, HttpStatusCode.Accepted)]
    [InlineData(500, HttpStatusCode.ServiceUnavailable)]
    [InlineData(501, HttpStatusCode.ServiceUnavailable)]
    public async Task The_queue_takes_500_unsent_requests_and_the_next_is_the_503(int unsent, HttpStatusCode expected)
    {
        await using var rig = await QueueRig.StartAsync();
        await rig.Api.DisposeAsync();
        rig.Sql($"""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {unsent})
            INSERT INTO queue (idempotency_key, site, kind, request_hash, body, email, client_ip, user_agent, received_at, state, next_attempt_at)
            SELECT 'key-' || i, 'lan', 'consultation', 'h', x'7b7d', 'p' || i || '@example.test', '203.0.113.1', 'ua', '2026-11-23T00:00:00.0000000Z', 'pending', '2999-01-01T00:00:00.0000000Z'
            FROM n
            """);

        using var response = await rig.Consult(Site.Lan, Email);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.Accepted, response.Headers.Contains("X-Queued"));
        Assert.Equal(expected == HttpStatusCode.Accepted ? unsent + 1 : unsent, rig.Rows().Count);
    }

    [Fact]
    public async Task A_retry_of_a_request_that_was_taken_is_answered_when_the_queue_is_full()
    {
        await using var rig = await QueueRig.StartAsync();
        var key = Guid.NewGuid().ToString("D");
        using var first = await rig.Consult(Site.Lan, Email, key: key);
        rig.Sql($"""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 499)
            INSERT INTO queue (idempotency_key, site, kind, request_hash, body, email, client_ip, user_agent, received_at, state, next_attempt_at)
            SELECT 'key-' || i, 'lan', 'consultation', 'h', x'7b7d', 'p' || i || '@example.test', '203.0.113.1', 'ua', '2026-11-23T00:00:00.0000000Z', 'pending', '2999-01-01T00:00:00.0000000Z'
            FROM n
            """);

        using var retry = await rig.Consult(Site.Lan, Email, key: key);

        AssertQueued(retry);
    }

    // ---- Limits.

    [Fact]
    public async Task The_consultation_limit_is_three_in_fifteen_minutes_for_each_client_and_the_booking_limit_five()
    {
        await using var rig = await QueueRig.StartAsync();

        var consultations = new List<HttpResponseMessage>();
        for (var i = 0; i < 4; i++)
        {
            consultations.Add(await rig.Consult(Site.Lan, $"person{i}@example.test", remote: "203.0.113.77"));
        }

        var bookings = new List<HttpResponseMessage>();
        for (var i = 0; i < 6; i++)
        {
            bookings.Add(await rig.Book(Site.Lan, $"book{i}@example.test", quote: $"{i + 1:D8}", time: $"{8 + i:D2}:00", remote: "203.0.113.78"));
        }

        Assert.Equal([202, 202, 202, 429], consultations.Select(r => (int)r.StatusCode));
        Assert.Equal(429, (int)bookings[5].StatusCode);
        var limited = await AssertRefusedAsync(consultations[3], HttpStatusCode.TooManyRequests);
        Assert.Equal(RatePolicies.Get(RatePolicies.ConsultationCreate).Detail, limited.GetProperty("detail").GetString());
        Assert.True(consultations[3].Headers.Contains("Retry-After"));
        // The bookings after the first were refused by the 24 hours (one email each): the limit counted every one of the six.
        Assert.Equal(RatePolicies.Get(RatePolicies.Booking).Detail, (await QueueRig.JsonOf(bookings[5])).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task The_limit_is_the_clients_own_and_a_tunnel_listener_client_is_the_one_cloudflare_names()
    {
        await using var rig = await QueueRig.StartAsync();
        for (var i = 0; i < 3; i++)
        {
            using var ok = await rig.Consult(Site.Lan, $"person{i}@example.test", remote: "203.0.113.77");
            AssertQueued(ok);
        }

        using var sameClient = await rig.Consult(Site.Lan, "x@example.test", remote: "203.0.113.77");
        using var otherClient = await rig.Consult(Site.Lan, "y@example.test", remote: "203.0.113.78");
        using var tunnel = await rig.PostAsync(
            "/api/lan/consultations",
            Bodies.Consultation(Site.Lan, "z@example.test"),
            remote: "127.0.0.1",
            configure: request =>
            {
                request.Headers.Add(EdgeHost.LocalPortHeader, EdgeHost.TunnelPort.ToString());
                request.Headers.Add("CF-Connecting-IP", "198.51.100.200");
            });

        await AssertRefusedAsync(sameClient, HttpStatusCode.TooManyRequests);
        AssertQueued(otherClient);
        AssertQueued(tunnel);
        Assert.Equal("198.51.100.200", rig.Rows("email = 'z@example.test'")[0]["client_ip"]);
    }

    // ---- What is kept of the user agent.

    [Fact]
    public async Task The_user_agent_kept_is_printable_ascii_cut_at_200_so_the_replay_can_always_send_it()
    {
        await using var rig = await QueueRig.StartAsync();
        var agent = "Mozilla/5.0 (X11; café 中文) " + new string('a', 300);

        using var response = await rig.PostAsync(
            "/api/lan/consultations",
            Bodies.Consultation(Site.Lan, Email),
            configure: request => request.Headers.TryAddWithoutValidation("User-Agent", agent));

        AssertQueued(response);
        var kept = (string)Assert.Single(rig.Rows())["user_agent"]!;
        Assert.True(kept.Length <= 200);
        // The bytes over 127 are gone and nothing else is touched.
        Assert.StartsWith("Mozilla/5.0 (X11; caf ) aaa", kept);
        Assert.Equal(200, kept.Length);
        Assert.All(kept, c => Assert.InRange(c, ' ', '~'));
        // And HttpClient takes it as a header value.
        using var message = new HttpRequestMessage();
        Assert.True(message.Headers.TryAddWithoutValidation("User-Agent", kept));
    }

    [Fact]
    public void A_user_agent_with_control_characters_or_bytes_over_127_keeps_only_the_printable_ascii()
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Headers.UserAgent = "a\u0001b\u007fcÿde\tf  ";

        Assert.Equal("abcdef", OfflineIntake.UserAgentOf(context.Request));
        context.Request.Headers.UserAgent = string.Empty;
        Assert.Equal(string.Empty, OfflineIntake.UserAgentOf(context.Request));
    }

    // ---- The proxy's decisions about when to take in.

    [Fact]
    public async Task While_the_api_is_up_a_write_is_forwarded_and_nothing_is_queued()
    {
        await using var rig = await QueueRig.StartAsync(down: false);
        rig.Api.Other = async context =>
        {
            context.Response.StatusCode = 201;
            await context.Response.WriteAsync("{\"requestNumber\":\"12345678\"}");
        };

        using var response = await rig.Consult(Site.Lan, Email);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(response.Headers.Contains("X-Queued"));
        Assert.Empty(rig.Rows());
        var forwarded = Assert.Single(rig.Api.Forwarded);
        Assert.Equal(Bodies.Consultation(Site.Lan, Email), forwarded.Body);
    }

    [Fact]
    public async Task A_forward_that_cannot_connect_takes_the_write_in_and_marks_the_api_down()
    {
        await using var rig = await QueueRig.StartAsync(down: false);
        await rig.Api.DisposeAsync();

        using var response = await rig.Consult(Site.Lan, Email);

        AssertQueued(response);
        Assert.True(rig.Host.Health.IsDown);
        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task A_connect_that_times_out_takes_the_write_in_because_the_request_was_never_sent()
    {
        // An address nothing answers: the connect either times out or is refused at once by the network (which one depends on where this
        // runs). Both are failures before the request was sent.
        using var data = new DataDir();
        await using var host = await EdgeHost.StartAsync(
            new WebRoot().WithSites("lan"),
            "http://10.255.255.1:81",
            new Dictionary<string, string?> { ["Edge:ApiConnectTimeout"] = "00:00:00.3" },
            data: data);
        var request = host.Request(HttpMethod.Post, "/api/lan/consultations", Lan, "198.51.100.1");
        request.Content = new StringContent(Bodies.Consultation(Site.Lan, Email), Encoding.UTF8, "application/json");

        using var response = await host.Client.SendAsync(request);

        AssertQueued(response);
    }

    [Fact]
    public async Task A_slow_api_past_the_activity_timeout_is_the_503_and_the_write_is_never_taken_in_because_the_api_may_have_done_it()
    {
        await using var rig = await QueueRig.StartAsync(
            down: false,
            settings: new Dictionary<string, string?> { ["Edge:ApiActivityTimeout"] = "00:00:00.4" });
        rig.Api.Other = context => Task.Delay(TimeSpan.FromSeconds(5), context.RequestAborted);

        using var consultation = await rig.Consult(Site.Lan, Email);
        using var booking = await rig.Book(Site.Lan, Email);

        // The API was sent both requests and is still working on them.
        Assert.Equal(2, rig.Api.Forwarded.Count);
        await AssertNotQueuedAsync(consultation, rig);
        await AssertNotQueuedAsync(booking, rig);
    }

    [Fact]
    public async Task An_api_that_resets_the_connection_after_the_request_is_the_503_and_the_write_is_not_taken_in()
    {
        await using var rig = await QueueRig.StartAsync(down: false);
        rig.Api.Other = context =>
        {
            context.Abort();
            return Task.CompletedTask;
        };

        using var response = await rig.Consult(Site.Lan, Email);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(response.Headers.Contains("X-Queued"));
        Assert.Single(rig.Api.Forwarded);
        Assert.Empty(rig.Rows());
    }

    private const string ConnectTimeoutText = "A connection could not be established within the configured ConnectTimeout.";

    // What YARP and the handler really put in a failure, by kind: a refused connection, a connect timeout (YARP says RequestTimedOut), an
    // activity timeout (RequestTimedOut too: the API has the request and is slow) and a reset.
    public static TheoryData<string, Yarp.ReverseProxy.Forwarder.ForwarderError, Exception?, bool> Failures() => new()
    {
        { "refused", Yarp.ReverseProxy.Forwarder.ForwarderError.Request, new HttpRequestException("x", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused)), true },
        { "no route", Yarp.ReverseProxy.Forwarder.ForwarderError.Request, new HttpRequestException("x", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostUnreachable)), true },
        { "connect timeout", Yarp.ReverseProxy.Forwarder.ForwarderError.RequestTimedOut, new TaskCanceledException("x", new TimeoutException(ConnectTimeoutText)), true },
        { "connect timeout wrapped", Yarp.ReverseProxy.Forwarder.ForwarderError.Request, new HttpRequestException("x", new TimeoutException(ConnectTimeoutText)), true },
        {
            "activity timeout",
            Yarp.ReverseProxy.Forwarder.ForwarderError.RequestTimedOut,
            new TaskCanceledException("x", new IOException("Unable to read data from the transport connection", new System.Net.Sockets.SocketException(125))),
            false
        },
        { "activity timeout with no cause", Yarp.ReverseProxy.Forwarder.ForwarderError.RequestTimedOut, new TaskCanceledException("x"), false },
        {
            "activity timeout that names itself",
            Yarp.ReverseProxy.Forwarder.ForwarderError.RequestTimedOut,
            new TaskCanceledException("x", new TimeoutException("The request was canceled due to the configured ActivityTimeout of 00:00:30 elapsing.")),
            false
        },
        { "a timeout of any other text", Yarp.ReverseProxy.Forwarder.ForwarderError.Request, new HttpRequestException("x", new TimeoutException()), false },
        {
            "a timeout on a connection that was made",
            Yarp.ReverseProxy.Forwarder.ForwarderError.RequestTimedOut,
            new IOException("x", new TimeoutException(ConnectTimeoutText)),
            false
        },
        {
            "a reset",
            Yarp.ReverseProxy.Forwarder.ForwarderError.Request,
            new HttpRequestException("x", new IOException("y", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset))),
            false
        },
        { "a refused connection that was canceled", Yarp.ReverseProxy.Forwarder.ForwarderError.RequestCanceled, new HttpRequestException("x", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused)), false },
        { "a request body that failed", Yarp.ReverseProxy.Forwarder.ForwarderError.RequestBodyClient, new HttpRequestException("x", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused)), false },
        { "a response that failed", Yarp.ReverseProxy.Forwarder.ForwarderError.ResponseHeaders, new TimeoutException(ConnectTimeoutText), false },
        { "a response body that failed", Yarp.ReverseProxy.Forwarder.ForwarderError.ResponseBodyDestination, new TimeoutException(ConnectTimeoutText), false },
        { "no exception", Yarp.ReverseProxy.Forwarder.ForwarderError.RequestTimedOut, null, false },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Only_a_failure_before_the_request_was_sent_lets_a_write_be_taken_in(
        string name,
        Yarp.ReverseProxy.Forwarder.ForwarderError error,
        Exception? exception,
        bool taken) =>
        Assert.True(taken == Proxy.ApiProxy.RequestNotSent(error, exception), name);

    [Fact]
    public async Task A_header_the_api_sets_that_only_the_edge_sets_is_never_passed_on()
    {
        await using var rig = await QueueRig.StartAsync(down: false);
        rig.Api.Other = context =>
        {
            context.Response.StatusCode = 400;
            context.Response.Headers["X-Queued"] = "true";
            context.Response.Headers["X-Refusal-Kept"] = "true";
            context.Response.Headers["X-Data-As-Of"] = "2026-01-01T00:00:00Z";
            return Task.CompletedTask;
        };

        using var response = await rig.Consult(Site.Lan, Email);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(response.Headers.Contains("X-Queued"));
        Assert.False(response.Headers.Contains("X-Refusal-Kept"));
        Assert.False(response.Headers.Contains("X-Data-As-Of"));
    }

    [Fact]
    public async Task A_write_the_intake_does_not_take_is_forwarded_when_the_breaker_is_wrong_and_the_api_is_up()
    {
        await using var rig = await QueueRig.StartAsync(down: true);
        rig.Api.Other = context =>
        {
            context.Response.StatusCode = 201;
            return Task.CompletedTask;
        };

        // A car install is never queued: with the breaker Down it is still tried against the API.
        using var response = await rig.Book(Site.Car, Email, kind: "car-install");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Single(rig.Api.Forwarded);
        Assert.Empty(rig.Rows());
    }

    [Fact]
    public async Task A_write_that_the_intake_refused_for_its_limit_is_not_asked_again_after_a_failed_forward()
    {
        // Down breaker, queue full: the intake says no, the forward cannot connect, and the visitor's permit was spent once.
        await using var rig = await QueueRig.StartAsync();
        await rig.Api.DisposeAsync();
        rig.Sql($"""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 500)
            INSERT INTO queue (idempotency_key, site, kind, request_hash, body, email, client_ip, user_agent, received_at, state, next_attempt_at)
            SELECT 'key-' || i, 'lan', 'consultation', 'h', x'7b7d', 'p' || i || '@example.test', '203.0.113.1', 'ua', '2026-11-23T00:00:00.0000000Z', 'pending', '2999-01-01T00:00:00.0000000Z'
            FROM n
            """);
        var remote = "203.0.113.90";

        for (var i = 0; i < 3; i++)
        {
            using var response = await rig.Consult(Site.Lan, $"person{i}@example.test", remote: remote);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        // Three requests, three permits: the fourth is the limit, not a 503.
        using var fourth = await rig.Consult(Site.Lan, "person3@example.test", remote: remote);
        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
    }

    [Fact]
    public async Task The_edge_never_logs_what_a_visitor_sent()
    {
        await using var rig = await QueueRig.StartAsync();
        using var ok = await rig.Consult(Site.Lan, Email, key: "0f8fad5b-d9cb-469f-a165-70867728950e", remote: "203.0.113.55");
        rig.Sql("CREATE TRIGGER disk_full BEFORE INSERT ON queue BEGIN SELECT RAISE(ABORT, 'full'); END");
        using var bad = await rig.Consult(Site.Lan, "other@example.test", key: "1f8fad5b-d9cb-469f-a165-70867728950e", remote: "203.0.113.56");

        var text = string.Join("\n", rig.Host.Logs.Lines.Select(l => l.Message));
        foreach (var secret in new[] { Email, "other@example.test", "0f8fad5b", "1f8fad5b", "203.0.113.55", "203.0.113.56", "Jane", "Cox", rig.Host.Key })
        {
            Assert.DoesNotContain(secret, text);
        }
    }
}
