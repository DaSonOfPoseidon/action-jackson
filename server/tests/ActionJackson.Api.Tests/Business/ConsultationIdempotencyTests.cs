using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Business;

// A consultation request takes the booking's optional Idempotency-Key: a retry of the same request (a browser's, or the edge's replay of
// a request it queued) is answered with the first 201, with one row and one set of emails, never two.
public class ConsultationIdempotencyTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string KeyHeader = "Idempotency-Key";
    private const string ReplayHeader = "Idempotent-Replayed";

    private readonly FormsHost host = new(database);

    public void Dispose() => host.Dispose();

    public static TheoryData<string> Sites => new() { "lan", "car" };

    private static string NewKey() => Guid.NewGuid().ToString("D");

    private static string PathOf(string site) => $"/api/{site}/consultations";

    private static JsonObject BodyOf(string site, string? email = null) =>
        site == "car" ? CarForms.Consultation(email) : Forms.Consultation(email);

    private Task<HttpResponseMessage> Keyed(string site, JsonNode body, string key) =>
        host.Post(PathOf(site), body, configure: request => request.Headers.TryAddWithoutValidation(KeyHeader, key));

    private static bool Replayed(HttpResponseMessage response) =>
        response.Headers.TryGetValues(ReplayHeader, out var values) && values.Contains("true");

    private async Task<int> Rows(string site, string email)
    {
        if (site == "car")
        {
            await using var car = database.Car();
            return await car.ConsultationRequests.CountAsync(r => r.Email == email);
        }

        await using var lan = database.Lan();
        return await lan.ConsultationRequests.CountAsync(r => r.Email == email);
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task The_same_key_and_body_answer_the_first_201_with_one_row_and_one_set_of_emails(string site)
    {
        var email = Forms.NewEmail();
        var key = NewKey();
        var body = BodyOf(site, email);

        using var first = await Keyed(site, body, key);
        using var second = await Keyed(site, body, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.False(first.Headers.Contains(ReplayHeader));
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.True(Replayed(second));
        Assert.Equal("application/json", second.Content.Headers.ContentType?.MediaType);
        var number = (await FormsHost.Json(first)).GetProperty("requestNumber").GetString();
        var again = await FormsHost.Json(second);
        Assert.Equal(number, again.GetProperty("requestNumber").GetString());
        Assert.Single(again.EnumerateObject());
        Assert.Equal(1, await Rows(site, email));
        await using var core = database.Core();
        Assert.Equal(1, await core.EmailOutbox.CountAsync(m => m.Template == "consultation-ack" && m.ToAddress == email));
        Assert.Equal(1, await core.EmailOutbox.CountAsync(m => m.Template == "consultation-admin" && m.Subject.Contains(number!)));
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task A_retry_after_the_cooldown_is_still_the_first_answer_and_not_a_second_request(string site)
    {
        var email = Forms.NewEmail();
        var key = NewKey();
        var body = BodyOf(site, email);

        using var first = await Keyed(site, body, key);
        host.Time.Advance(TimeSpan.FromMinutes(30));
        using var second = await Keyed(site, body, key);

        Assert.True(Replayed(second));
        Assert.Equal(1, await Rows(site, email));
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task The_receipt_is_stored_with_the_site_endpoint_hash_status_and_body(string site)
    {
        var key = NewKey();
        using var response = await Keyed(site, BodyOf(site), key);
        var number = (await FormsHost.Json(response)).GetProperty("requestNumber").GetString();

        await using var core = database.Core();
        var receipt = await core.EdgeReceipts.SingleAsync(r => r.IdempotencyKey == key);

        Assert.Equal(site == "car" ? Site.Car : Site.Lan, receipt.Site);
        Assert.Equal($"POST /api/{site}/consultations", receipt.Endpoint);
        Assert.Matches("^[0-9a-f]{64}$", receipt.RequestHash);
        Assert.Equal(201, receipt.ResponseStatus);
        Assert.Equal(number, JsonDocument.Parse(receipt.ResponseBody).RootElement.GetProperty("requestNumber").GetString());
        Assert.Equal(host.Time.GetUtcNow(), receipt.CreatedAt);
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task The_same_key_with_another_body_is_a_422_and_saves_nothing(string site)
    {
        var key = NewKey();
        var other = Forms.NewEmail();
        using var created = await Keyed(site, BodyOf(site), key);

        using var reused = await Keyed(site, BodyOf(site, other), key);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var problem = await FormsHost.AssertProblem(reused, (HttpStatusCode)422);
        Assert.Equal("This idempotency key was used for a different request.", problem.GetProperty("detail").GetString());
        Assert.False(reused.Headers.Contains(ReplayHeader));
        Assert.Equal(0, await Rows(site, other));
    }

    [DbFact]
    public async Task A_key_used_for_the_other_sites_consultation_is_a_422()
    {
        var key = NewKey();
        var body = Forms.Consultation();
        using var lan = await Keyed("lan", body, key);

        using var car = await Keyed("car", body, key);

        Assert.Equal(HttpStatusCode.Created, lan.StatusCode);
        await FormsHost.AssertProblem(car, (HttpStatusCode)422);
    }

    [DbTheory]
    [InlineData("abc")]
    [InlineData("   ")]
    [InlineData("0f8fad5bd9cb469fa16570867728950e")]
    [InlineData("{0f8fad5b-d9cb-469f-a165-70867728950e}")]
    public async Task A_key_that_is_not_a_uuid_is_a_400_and_saves_nothing(string key)
    {
        var email = Forms.NewEmail();

        using var response = await Keyed("lan", Forms.Consultation(email), key);

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty(KeyHeader, out _));
        Assert.Equal(0, await Rows("lan", email));
    }

    [DbFact]
    public async Task Two_key_headers_are_a_400()
    {
        using var response = await host.Post(
            PathOf("lan"),
            Forms.Consultation(),
            configure: r =>
            {
                r.Headers.TryAddWithoutValidation(KeyHeader, NewKey());
                r.Headers.TryAddWithoutValidation(KeyHeader, NewKey());
            });

        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [DbFact]
    public async Task A_key_in_capitals_is_the_same_key()
    {
        var key = NewKey();
        var body = Forms.Consultation();
        using var first = await Keyed("lan", body, key);

        using var second = await Keyed("lan", body, key.ToUpperInvariant());

        Assert.True(Replayed(second));
    }

    [DbFact]
    public async Task No_key_is_as_before_no_receipt_and_the_cooldown_answers_a_retry()
    {
        var body = Forms.Consultation();
        await using var core = database.Core();
        var receipts = await core.EdgeReceipts.CountAsync();

        using var first = await host.Post(PathOf("lan"), body);
        using var second = await host.Post(PathOf("lan"), body);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        await FormsHost.AssertProblem(second, HttpStatusCode.TooManyRequests);
        Assert.Equal(receipts, await core.EdgeReceipts.CountAsync());
    }

    [DbFact]
    public async Task A_refusal_is_not_stored_so_a_retry_with_the_key_is_decided_again()
    {
        var email = Forms.NewEmail();
        var key = NewKey();
        using var first = await host.Post(PathOf("lan"), Forms.Consultation(email));
        host.Time.Advance(TimeSpan.FromMinutes(1));
        var body = Forms.Consultation(email);

        using var tooSoon = await Keyed("lan", body, key);
        await using (var core = database.Core())
        {
            Assert.False(await core.EdgeReceipts.AnyAsync(r => r.IdempotencyKey == key));
        }

        host.Time.Advance(TimeSpan.FromMinutes(20));
        using var retried = await Keyed("lan", body, key);

        await FormsHost.AssertProblem(tooSoon, HttpStatusCode.TooManyRequests);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        Assert.False(Replayed(retried));
    }

    [DbFact]
    public async Task A_validation_error_with_a_key_stores_nothing()
    {
        var key = NewKey();
        var body = Forms.Consultation();
        body["interestedServices"] = new JsonArray();

        using var response = await Keyed("lan", body, key);

        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        await using var core = database.Core();
        Assert.False(await core.EdgeReceipts.AnyAsync(r => r.IdempotencyKey == key));
    }

    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task Parallel_requests_with_one_key_and_body_make_one_row_one_set_of_emails_and_one_answer(string site)
    {
        var email = Forms.NewEmail();
        var key = NewKey();
        var body = BodyOf(site, email);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Keyed(site, body, key)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var numbers = new List<string?>();
        foreach (var response in responses)
        {
            numbers.Add((await FormsHost.Json(response)).GetProperty("requestNumber").GetString());
        }

        Assert.Single(numbers.Distinct());
        Assert.Equal(1, responses.Count(r => !Replayed(r)));
        Assert.Equal(1, await Rows(site, email));
        await using var core = database.Core();
        Assert.Equal(1, await core.EmailOutbox.CountAsync(m => m.Template == "consultation-ack" && m.ToAddress == email));
        Assert.Equal(1, await core.EdgeReceipts.CountAsync(r => r.IdempotencyKey == key));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    // Different emails take different email locks, so only the key's lock makes the second request find the first one's receipt.
    [DbTheory]
    [MemberData(nameof(Sites))]
    public async Task Parallel_requests_that_share_a_key_but_not_an_email_make_one_row_and_a_422(string site)
    {
        for (var round = 0; round < 5; round++)
        {
            var first = Forms.NewEmail();
            var second = Forms.NewEmail();
            var key = NewKey();

            var responses = await Task.WhenAll(
                Keyed(site, BodyOf(site, first), key),
                Keyed(site, BodyOf(site, second), key));

            Assert.Equal([201, 422], responses.Select(r => (int)r.StatusCode).Order().ToList());
            Assert.Equal(1, await Rows(site, first) + await Rows(site, second));
            await using var core = database.Core();
            Assert.Equal(1, await core.EdgeReceipts.CountAsync(r => r.IdempotencyKey == key));
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }
}
