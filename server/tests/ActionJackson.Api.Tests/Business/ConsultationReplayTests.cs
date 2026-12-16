using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Platform;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ActionJackson.Api.Tests.Business;

// A consultation request the edge queued while the API was down and sends again (X-Edge-Replay, with the edge's key): it skips the
// public limits, is saved like any other, and when it is refused (a 4xx) the refusal is kept in the site's offline_refusals table for an
// admin, never dropped. Nothing is kept for a request that is not a replay.
public class ConsultationReplayTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string ReceivedAt = "2026-11-23T10:15:30.123456Z";

    private readonly FormsHost host = new(database);

    public void Dispose() => host.Dispose();

    public static TheoryData<string> Sites => new() { "lan", "car" };

    private static string PathOf(string site) => $"/api/{site}/consultations";

    private static JsonObject BodyOf(string site, string? email = null) =>
        site == "car" ? CarForms.Consultation(email) : Forms.Consultation(email);

    private static string NewKey() => Guid.NewGuid().ToString("D");

    private Task<HttpResponseMessage> Replay(string site, JsonNode body, string? key = null, string? client = null, string receivedAt = ReceivedAt) =>
        host.Post(
            PathOf(site),
            body,
            client,
            configure: request =>
            {
                request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, receivedAt);
                if (key is not null)
                {
                    request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
                }
            });

    private async Task<List<OfflineRefusal>> Refusals(string site, string? key = null, string? email = null)
    {
        await using ActionJackson.Data.BusinessDbContext db = site == "car" ? database.Car() : database.Lan();
        return await db.OfflineRefusals
            .AsNoTracking()
            .Where(r => (key == null || r.IdempotencyKey == key) && (email == null || r.Email == email))
            .ToListAsync();
    }

    private static async Task Sql(TestDatabase target, string sql)
    {
        await using var connection = await target.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task A_replay_is_saved_like_any_consultation(string site)
    {
        var email = Forms.NewEmail();

        using var response = await Replay(site, BodyOf(site, email), NewKey());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Empty(FormsHost.KeptValues(response));
        var number = (await FormsHost.Json(response)).GetProperty("requestNumber").GetString();
        await using var core = database.Core();
        Assert.Equal(1, await core.EmailOutbox.CountAsync(m => m.Template == "consultation-ack" && m.ToAddress == email));
        Assert.Equal(1, await core.EmailOutbox.CountAsync(m => m.Template == "consultation-admin" && m.Subject.Contains(number!)));
        Assert.Empty(await Refusals(site, email: email));
    }

    [DbFact]
    public async Task A_replay_without_a_key_is_saved_too()
    {
        var email = Forms.NewEmail();

        using var response = await Replay("lan", Forms.Consultation(email));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await using var lan = database.Lan();
        Assert.True(await lan.ConsultationRequests.AnyAsync(r => r.Email == email));
    }

    [DbFact]
    public async Task A_replay_that_was_saved_is_answered_again_from_its_receipt()
    {
        var key = NewKey();
        var body = Forms.Consultation();
        using var first = await Replay("lan", body, key);

        using var second = await Replay("lan", body, key);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.True(second.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(
            (await FormsHost.Json(first)).GetProperty("requestNumber").GetString(),
            (await FormsHost.Json(second)).GetProperty("requestNumber").GetString());
    }

    // Three consultations per 15 minutes per client IP for a visitor; a queue replayed after an outage is all from one address.
    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task A_replay_skips_the_consultation_limit_and_an_ordinary_request_from_the_same_client_does_not(string site)
    {
        var client = FormsHost.NewClient();

        for (var i = 0; i < 6; i++)
        {
            using var replayed = await Replay(site, BodyOf(site), NewKey(), client);
            Assert.Equal(HttpStatusCode.Created, replayed.StatusCode);
        }

        // The replays did not use the client's budget: it still has all three of its own.
        for (var i = 0; i < 3; i++)
        {
            using var own = await host.Post(PathOf(site), BodyOf(site), client);
            Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        }

        using var over = await host.Post(PathOf(site), BodyOf(site), client);
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
    }

    [DbFact]
    public async Task A_replay_header_that_is_not_trusted_is_limited_like_any_request()
    {
        var client = FormsHost.NewClient();
        Task<HttpResponseMessage> Untrusted(string? header, bool withKey) =>
            host.Post(
                PathOf("lan"),
                Forms.Consultation(),
                client,
                configure: request =>
                {
                    if (!withKey)
                    {
                        request.Headers.Remove(EdgeOptions.KeyHeader);
                    }

                    request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, header ?? ReceivedAt);
                });

        // A key that is valid but a time that is not a replay's (more than five minutes ahead of the clock): an ordinary request.
        for (var i = 0; i < 3; i++)
        {
            using var response = await Untrusted("2026-11-23T12:05:01Z", true);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        using var limited = await Untrusted("2026-11-23T12:05:01Z", true);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        // No edge key at all: the connection's address is the bucket, whatever the header says, and the request is no replay.
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            using var response = await Untrusted(null, false);
            statuses.Add(response.StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task A_refused_replay_is_answered_as_usual_and_kept_in_its_sites_table_only(string site)
    {
        var email = Forms.NewEmail();
        var key = NewKey();
        var body = BodyOf(site, email);
        body["interestedServices"] = new JsonArray();
        var text = body.ToJsonString();

        using var response = await host.PostText(
            PathOf(site),
            text,
            configure: request =>
            {
                request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            });

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.Equal(["true"], FormsHost.KeptValues(response));
        Assert.True(problem.GetProperty("errors").TryGetProperty("interestedServices", out _));
        var row = Assert.Single(await Refusals(site, key: key));
        Assert.Equal("consultation", row.Kind);
        Assert.Equal(400, row.Status);
        Assert.Equal(DateTimeOffset.Parse(ReceivedAt, null, System.Globalization.DateTimeStyles.AssumeUniversal), row.ReceivedAt);
        Assert.Equal(host.Time.GetUtcNow(), row.RefusedAt);
        Assert.Equal(problem.GetProperty("title").GetString(), row.Title);
        Assert.Equal(email, row.Email);
        Assert.Equal("Jane O'Neil", row.Name);
        Assert.Equal("(555) 123-4567", row.Phone);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(text), JsonNode.Parse(row.Body!)));
        var errors = JsonNode.Parse(row.Errors)!.AsObject();
        Assert.True(errors.ContainsKey("interestedServices"));
        Assert.Equal(key, row.IdempotencyKey);
        Assert.Empty(await Refusals(site == "lan" ? "car" : "lan", key: key));

        // Nothing was saved or queued for it, and no receipt was stored.
        await using var core = database.Core();
        Assert.False(await core.EdgeReceipts.AnyAsync(r => r.IdempotencyKey == key));
        Assert.False(await core.EmailOutbox.AnyAsync(m => m.ToAddress == email));
    }

    [DbFact]
    public async Task A_refused_replay_sent_again_is_one_row_not_two()
    {
        var key = NewKey();
        var body = Forms.Consultation();
        body["interestedServices"] = new JsonArray();

        using var first = await Replay("lan", body, key);
        using var second = await Replay("lan", body, key);

        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Equal(["true"], FormsHost.KeptValues(first));
        Assert.Equal(["true"], FormsHost.KeptValues(second));
        Assert.Single(await Refusals("lan", key: key));
    }

    [DbFact]
    public async Task A_refused_replay_without_a_key_still_writes_its_row_each_time()
    {
        var email = Forms.NewEmail();
        var body = Forms.Consultation(email);
        body["interestedServices"] = new JsonArray();

        using var first = await Replay("lan", body);
        using var second = await Replay("lan", body);

        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        var rows = await Refusals("lan", email: email);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Null(row.IdempotencyKey));
    }

    // The customer was told "received" at the edge, so the 10 minutes are not counted against a replay (the edge applies that rule at
    // intake, from the time it received the request).
    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task A_replay_inside_the_cooldown_is_saved(string site)
    {
        var email = Forms.NewEmail();
        using var first = await host.Post(PathOf(site), BodyOf(site, email));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var key = NewKey();

        using var replayed = await Replay(site, BodyOf(site, email), key);

        Assert.Equal(HttpStatusCode.Created, replayed.StatusCode);
        Assert.Empty(await Refusals(site, email: email));
        await using var db = site == "car" ? (ActionJackson.Data.BusinessDbContext)database.Car() : database.Lan();
        Assert.Equal(2, await db.ConsultationRequests.CountAsync(r => r.Email == email));
        await using var core = database.Core();
        Assert.True(await core.EdgeReceipts.AnyAsync(r => r.IdempotencyKey == key));
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task Two_replays_of_one_email_with_different_keys_are_two_requests(string site)
    {
        var email = Forms.NewEmail();

        using var first = await Replay(site, BodyOf(site, email), NewKey());
        using var second = await Replay(site, BodyOf(site, email), NewKey());

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var firstNumber = (await FormsHost.Json(first)).GetProperty("requestNumber").GetString();
        var secondNumber = (await FormsHost.Json(second)).GetProperty("requestNumber").GetString();
        Assert.NotEqual(firstNumber, secondNumber);
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task Two_replays_with_one_key_are_one_request_and_its_receipt(string site)
    {
        var email = Forms.NewEmail();
        var key = NewKey();
        using var first = await Replay(site, BodyOf(site, email), key);
        var body = BodyOf(site, email);

        using var second = await Replay(site, body, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.True(second.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(
            (await FormsHost.Json(first)).GetProperty("requestNumber").GetString(),
            (await FormsHost.Json(second)).GetProperty("requestNumber").GetString());
    }

    [DbFact]
    public async Task A_request_that_is_not_a_trusted_replay_still_gets_the_cooldown()
    {
        var email = Forms.NewEmail();
        using var first = await host.Post(PathOf("lan"), Forms.Consultation(email));
        await using var lan = database.Lan();
        var before = await lan.OfflineRefusals.CountAsync();

        // The replay header without the edge's key, a malformed received time, and one in the future: none of them is a replay.
        using var withoutKey = new HttpRequestMessage(HttpMethod.Post, PathOf("lan"))
        {
            Content = new StringContent(Forms.Consultation(email).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        withoutKey.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
        using var noKey = await host.Client.SendAsync(withoutKey);
        using var malformed = await Replay("lan", Forms.Consultation(email), NewKey(), receivedAt: "yesterday");
        using var future = await Replay("lan", Forms.Consultation(email), NewKey(), receivedAt: "2026-11-23T12:05:01Z");
        using var ordinary = await host.Post(PathOf("lan"), Forms.Consultation(email));

        await FormsHost.AssertProblem(noKey, HttpStatusCode.TooManyRequests);
        await FormsHost.AssertProblem(malformed, HttpStatusCode.TooManyRequests);
        await FormsHost.AssertProblem(future, HttpStatusCode.TooManyRequests);
        await FormsHost.AssertProblem(ordinary, HttpStatusCode.TooManyRequests);
        Assert.Empty(FormsHost.KeptValues(noKey));
        Assert.Empty(FormsHost.KeptValues(malformed));
        Assert.Empty(FormsHost.KeptValues(future));
        Assert.Empty(FormsHost.KeptValues(ordinary));
        Assert.Equal(before, await lan.OfflineRefusals.CountAsync());
    }

    [DbFact]
    public async Task A_key_used_for_a_different_request_is_a_422_that_is_kept()
    {
        var key = NewKey();
        using var first = await Replay("lan", Forms.Consultation(), key);
        var other = Forms.Consultation();

        using var second = await Replay("lan", other, key);

        await FormsHost.AssertProblem(second, (HttpStatusCode)422);
        Assert.Equal(["true"], FormsHost.KeptValues(second));
        // The key's row is the first refusal of that key, if any: this one has none, so it is kept under the key.
        var row = Assert.Single(await Refusals("lan", key: key));
        Assert.Equal(422, row.Status);
    }

    [DbFact]
    public async Task A_bad_key_on_a_replay_is_a_400_that_is_kept_without_a_key()
    {
        var email = Forms.NewEmail();

        using var response = await host.Post(
            PathOf("lan"),
            Forms.Consultation(email),
            configure: request =>
            {
                request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                request.Headers.TryAddWithoutValidation("Idempotency-Key", "not-a-uuid");
            });

        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.Equal(["true"], FormsHost.KeptValues(response));
        var row = Assert.Single(await Refusals("lan", email: email));
        Assert.Null(row.IdempotencyKey);
        Assert.Equal(400, row.Status);
    }

    [DbFact]
    public async Task Nothing_is_kept_for_a_request_that_is_not_a_replay()
    {
        var email = Forms.NewEmail();
        var body = Forms.Consultation(email);
        body["interestedServices"] = new JsonArray();
        await using var lan = database.Lan();
        var before = await lan.OfflineRefusals.CountAsync();

        using var plain = await host.Post(PathOf("lan"), body);
        using var keyed = await host.Post(PathOf("lan"), body, configure: r => r.Headers.TryAddWithoutValidation("Idempotency-Key", NewKey()));
        using var fakeFuture = await Replay("lan", body, receivedAt: "2026-11-23T12:05:01Z");

        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, keyed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, fakeFuture.StatusCode);
        Assert.Empty(FormsHost.KeptValues(plain));
        Assert.Empty(FormsHost.KeptValues(keyed));
        Assert.Empty(FormsHost.KeptValues(fakeFuture));
        Assert.Equal(before, await lan.OfflineRefusals.CountAsync());
    }

    [DbFact]
    public async Task A_request_without_the_edge_key_is_never_a_replay()
    {
        var email = Forms.NewEmail();
        var body = Forms.Consultation(email);
        body["interestedServices"] = new JsonArray();
        await using var lan = database.Lan();
        var before = await lan.OfflineRefusals.CountAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, PathOf("lan"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(FormsHost.KeptValues(response));
        Assert.Equal(before, await lan.OfflineRefusals.CountAsync());
    }

    [DbFact]
    public async Task A_body_that_is_not_json_is_kept_as_one_json_string()
    {
        var key = NewKey();

        using var response = await host.PostText(
            PathOf("lan"),
            "this is {not json",
            configure: r =>
            {
                r.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                r.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var row = Assert.Single(await Refusals("lan", key: key));
        Assert.Equal("this is {not json", JsonNode.Parse(row.Body!)!.GetValue<string>());
        Assert.Null(row.Email);
        Assert.Null(row.Name);
    }

    // jsonb refuses a NUL in a string, and a lone surrogate escape: such a body is valid JSON text, and a refusal row that failed to
    // write would be a 500, which the edge retries for ever.
    [DbTheory]
    [InlineData("{\"customer\":{\"name\":\"A\\u0000B\",\"email\":\"a@\\u0000b.com\",\"phone\":\"\\u0000\"}}")]
    [InlineData("{\"customer\":{\"name\":\"\\ud800\",\"email\":\"x\"}}")]
    [InlineData("{\"customer\":{\"name\":\"ok\",\"email\":\"e@example.com\"},\"x\":\"\\u0000\"}")]
    public async Task A_body_jsonb_cannot_hold_is_still_kept_and_answered_as_a_400(string text)
    {
        var key = NewKey();

        using var response = await host.PostText(
            PathOf("lan"),
            text,
            configure: r =>
            {
                r.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                r.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var row = Assert.Single(await Refusals("lan", key: key));
        Assert.NotNull(row.Body);
        Assert.DoesNotContain('\0', row.Name ?? "");
        Assert.DoesNotContain('\0', row.Email ?? "");
        Assert.DoesNotContain('\0', row.Phone ?? "");
    }

    [DbFact]
    public async Task A_body_over_the_limit_is_a_413_that_is_kept_with_no_body()
    {
        var key = NewKey();
        var big = $$"""{ "honeypot": "{{new string('x', 40 * 1024)}}" }""";

        using var response = await host.PostText(
            PathOf("lan"),
            big,
            configure: r =>
            {
                r.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                r.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(["true"], FormsHost.KeptValues(response));
        var row = Assert.Single(await Refusals("lan", key: key));
        Assert.Equal(413, row.Status);
        Assert.Null(row.Body);
    }

    [DbFact]
    public async Task A_content_type_that_is_refused_is_kept_with_no_body()
    {
        var key = NewKey();

        using var response = await host.PostText(
            PathOf("lan"),
            "<xml/>",
            contentType: "text/xml",
            configure: r =>
            {
                r.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                r.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            });

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(["true"], FormsHost.KeptValues(response));
        var row = Assert.Single(await Refusals("lan", key: key));
        Assert.Equal(415, row.Status);
        Assert.Null(row.Body);
    }

    [DbFact]
    public async Task Long_names_and_control_characters_are_cut_and_cleaned_for_the_list_but_the_body_is_as_received()
    {
        var key = NewKey();
        var body = Forms.Consultation();
        body["interestedServices"] = new JsonArray();
        body["customer"]!["name"] = "Jane\u0007\n" + new string('n', 400);
        body["customer"]!["phone"] = new string('9', 300);

        using var response = await Replay("lan", body, key);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var row = Assert.Single(await Refusals("lan", key: key));
        Assert.NotNull(row.Name);
        Assert.True(row.Name!.Length <= 200);
        Assert.DoesNotContain(row.Name, char.IsControl);
        Assert.StartsWith("Jane", row.Name);
        Assert.True(row.Phone!.Length <= 50);
        Assert.Contains("\\u0007", row.Body);
    }

    [DbFact]
    public async Task If_the_refusal_cannot_be_written_the_answer_is_a_500_so_the_edge_tries_again()
    {
        await using var own = await OwnDatabase.Create();
        using var ownHost = new FormsHost(own.Database);
        await Sql(own.Database, "DROP TABLE lan.offline_refusals");
        var body = Forms.Consultation();
        body["interestedServices"] = new JsonArray();

        using var response = await ownHost.Post(
            PathOf("lan"),
            body,
            configure: request => request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(FormsHost.KeptValues(response));
    }

    [DbFact]
    public async Task A_valid_replay_does_not_need_the_refusal_table()
    {
        await using var own = await OwnDatabase.Create();
        using var ownHost = new FormsHost(own.Database);
        await Sql(own.Database, "DROP TABLE lan.offline_refusals");

        using var response = await ownHost.Post(
            PathOf("lan"),
            Forms.Consultation(),
            configure: request => request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // A 5xx is for the sender to try again, so it is never kept as a refusal: the email outbox is gone, so the save fails after the checks.
    [DbFact]
    public async Task A_server_error_is_not_kept_as_a_refusal()
    {
        await using var own = await OwnDatabase.Create();
        using var ownHost = new FormsHost(own.Database);
        await Sql(own.Database, "DROP TABLE core.email_outbox");

        using var response = await ownHost.Post(
            PathOf("lan"),
            Forms.Consultation(),
            configure: request =>
            {
                request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                request.Headers.TryAddWithoutValidation("Idempotency-Key", NewKey());
            });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(FormsHost.KeptValues(response));
        await using var lan = own.Database.Lan();
        Assert.Empty(await lan.OfflineRefusals.ToListAsync());
        await using var core = own.Database.Core();
        Assert.Empty(await core.EdgeReceipts.ToListAsync());
    }

    // The contact is read from the body only for the list; whatever the body is, reading it never turns a refusal into a 500.
    [DbTheory]
    [InlineData("{\"\\ud800\":1,\"customer\":{\"name\":\"A\",\"email\":\"e@example.com\"}}")]
    [InlineData("{\"customer\":{\"\\ud800\":\"x\",\"name\":\"A\"}}")]
    [InlineData("{\"\\udc00\":{\"\\ud800\":[]}}")]
    [InlineData("[1,2,3]")]
    [InlineData("\"just a string\"")]
    [InlineData("null")]
    [InlineData("{\"customer\":\"not an object\",\"name\":5,\"email\":[\"a\"]}")]
    [InlineData("{\"customer\":{\"name\":\"\\ud800x\",\"email\":\"a@b.c\",\"phone\":\"\\udfff\"}}")]
    public async Task A_body_the_contact_cannot_be_read_from_is_still_kept_and_answered_as_a_400(string text)
    {
        var key = NewKey();

        using var response = await host.PostText(
            PathOf("lan"),
            text,
            configure: r =>
            {
                r.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                r.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var row = Assert.Single(await Refusals("lan", key: key));
        Assert.NotNull(row.Body);
    }
}
