using System.Net;
using System.Text.Json;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The admin's view of the public writes the edge queued while the API was down and the API then refused (offline_refusals): a list
// across both sites, each read through its own context; one refusal's detail; and resolving it (a delete with an audit row that
// never holds what the customer sent). Every route names a site that is exactly lan or car and a hyphenated GUID, else a 404.
public class OfflineRefusalAdminTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string List = "/api/admin/offline-refusals";

    private static readonly DateTimeOffset Base = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly AdminHost host = new(database);

    public void Dispose() => host.Dispose();

    private static string PathOf(string site, Guid id) => $"/api/admin/{site}/offline-refusals/{id:D}";

    private async Task<AdminSession> SignedIn(params string[] roles)
    {
        var user = await host.CreateUserAsync(roles: roles);
        var session = host.NewSession();
        using var response = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return session;
    }

    private async Task<OfflineRefusal> Seed(
        Site site,
        string name = "Jane Customer",
        string kind = "booking",
        int status = 409,
        DateTimeOffset? receivedAt = null,
        Guid? id = null,
        string? body = null,
        string errors = "{}")
    {
        var row = new OfflineRefusal
        {
            Kind = kind,
            ReceivedAt = receivedAt ?? Base,
            RefusedAt = (receivedAt ?? Base).AddMinutes(30),
            Status = status,
            Title = "Conflict",
            Detail = "This quote already has an appointment.",
            Errors = errors,
            Name = name,
            Email = $"{Guid.NewGuid():N}@example.com",
            Phone = "(555) 123-4567",
            Body = body ?? $$"""{"quoteNumber":"12345678","email":"x@example.com","note":"{{name}}"}""",
            IdempotencyKey = Guid.NewGuid().ToString("D"),
        };
        if (id is { } given)
        {
            row.Id = given;
        }

        await using BusinessDbContext db = site == Site.Car ? database.Car() : database.Lan();
        db.OfflineRefusals.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private async Task<bool> Exists(Site site, Guid id)
    {
        await using BusinessDbContext db = site == Site.Car ? database.Car() : database.Lan();
        return await db.OfflineRefusals.AnyAsync(r => r.Id == id);
    }

    private static Guid IdEndingWith(string tail) => Guid.Parse($"0193f5a0-1b2c-7d3e-8f40-{tail}");

    // ---- who may call ----

    [DbFact]
    public async Task Signed_out_every_endpoint_is_a_401_and_nothing_is_deleted()
    {
        var session = host.NewSession();
        var row = await Seed(Site.Lan);

        using var list = await session.Get(List);
        using var get = await session.Get(PathOf("lan", row.Id));
        using var delete = await session.Send(HttpMethod.Delete, PathOf("lan", row.Id), null, withToken: false);

        await FormsHost.AssertProblem(list, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(get, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(delete, HttpStatusCode.Unauthorized);
        Assert.True(await Exists(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task A_delete_without_the_antiforgery_token_is_a_400_and_deletes_nothing()
    {
        var session = await SignedIn();
        var row = await Seed(Site.Car);

        using var response = await session.Send(HttpMethod.Delete, PathOf("car", row.Id), null, withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await Exists(Site.Car, row.Id));
    }

    // ---- the list ----

    [DbFact]
    public async Task The_list_has_both_sites_newest_received_first_with_no_body_and_no_store()
    {
        var session = await SignedIn();
        // The newest dates in this class's shared database: no other test seeds a row later than Base + 30 years.
        var token = $"zz{Guid.NewGuid():N}"[..14];
        var oldest = await Seed(Site.Lan, $"{token} a", receivedAt: Base.AddYears(30).AddHours(1));
        var middle = await Seed(Site.Car, $"{token} b", "consultation", 400, Base.AddYears(30).AddHours(2));
        var newest = await Seed(Site.Lan, $"{token} c", receivedAt: Base.AddYears(30).AddHours(3));

        using var response = await session.Get($"{List}?limit=3");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var list = await AdminSession.Json(response);
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([newest.Id, middle.Id, oldest.Id], items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(["lan", "car", "lan"], items.Select(i => i.GetProperty("site").GetString()));
        var second = items[1];
        Assert.Equal("consultation", second.GetProperty("kind").GetString());
        Assert.Equal(400, second.GetProperty("status").GetInt32());
        Assert.Equal("Conflict", second.GetProperty("title").GetString());
        Assert.Equal($"{token} b", second.GetProperty("name").GetString());
        Assert.Equal(middle.Email, second.GetProperty("email").GetString());
        Assert.Equal("(555) 123-4567", second.GetProperty("phone").GetString());
        Assert.Equal(middle.ReceivedAt, second.GetProperty("receivedAt").GetDateTimeOffset());
        Assert.Equal(middle.RefusedAt, second.GetProperty("refusedAt").GetDateTimeOffset());
        Assert.False(second.TryGetProperty("body", out _), "the list never carries what the customer sent");
        Assert.False(second.TryGetProperty("errors", out _));
        Assert.False(second.TryGetProperty("idempotencyKey", out _));
    }

    [DbFact]
    public async Task The_site_filter_reads_one_site_only()
    {
        var session = await SignedIn();
        var lan = await Seed(Site.Lan, receivedAt: Base.AddYears(29));
        var car = await Seed(Site.Car, receivedAt: Base.AddYears(29).AddHours(1));

        using var onlyLan = await session.Get($"{List}?site=lan&limit=100");
        using var onlyCar = await session.Get($"{List}?site=car&limit=100");

        var lanIds = (await AdminSession.Json(onlyLan)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        var carIds = (await AdminSession.Json(onlyCar)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(lan.Id, lanIds);
        Assert.DoesNotContain(car.Id, lanIds);
        Assert.Contains(car.Id, carIds);
        Assert.DoesNotContain(lan.Id, carIds);
    }

    [DbTheory]
    [InlineData("site=main", "site")]
    [InlineData("site=LAN", "site")]
    [InlineData("site=lan,car", "site")]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=101", "limit")]
    [InlineData("limit=abc", "limit")]
    [InlineData("before=AAAA", "before")]
    [InlineData("before=not+a+cursor", "before")]
    public async Task A_bad_parameter_is_a_400_keyed_by_its_name(string query, string field)
    {
        var session = await SignedIn();

        using var response = await session.Get($"{List}?{query}");

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
    }

    [DbFact]
    public async Task A_parameter_given_twice_is_a_400_not_a_guess()
    {
        var session = await SignedIn();

        using var response = await session.Get($"{List}?site=lan&site=car");

        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
    }

    // ---- the detail ----

    [DbFact]
    public async Task The_detail_has_the_request_as_received_the_field_errors_and_the_key()
    {
        var session = await SignedIn();
        var row = await Seed(
            Site.Car,
            "Pat <b>Lee</b>",
            "consultation",
            400,
            body: """{"customer":{"name":"Pat <b>Lee</b>"},"n":1.50,"list":[1,2]}""",
            errors: """{"interestedServices":["Choose at least one service."]}""");

        using var response = await session.Get(PathOf("car", row.Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var detail = await AdminSession.Json(response);
        Assert.Equal("car", detail.GetProperty("site").GetString());
        Assert.Equal(row.Id, detail.GetProperty("id").GetGuid());
        Assert.Equal("consultation", detail.GetProperty("kind").GetString());
        Assert.Equal("Pat <b>Lee</b>", detail.GetProperty("name").GetString());
        Assert.Equal("This quote already has an appointment.", detail.GetProperty("detail").GetString());
        Assert.Equal(row.IdempotencyKey, detail.GetProperty("idempotencyKey").GetString());
        Assert.Equal("Choose at least one service.", detail.GetProperty("errors").GetProperty("interestedServices")[0].GetString());
        var body = detail.GetProperty("body");
        Assert.Equal("Pat <b>Lee</b>", body.GetProperty("customer").GetProperty("name").GetString());
        Assert.Equal(1.5m, body.GetProperty("n").GetDecimal());
    }

    [DbFact]
    public async Task A_body_kept_as_one_json_string_and_a_missing_body_are_both_answered()
    {
        var session = await SignedIn();
        var text = await Seed(Site.Lan, body: "\"this is {not json\"");
        await using (var db = database.Lan())
        {
            var none = new OfflineRefusal { Kind = "booking", ReceivedAt = Base, Status = 415, Title = "Unsupported Media Type" };
            db.OfflineRefusals.Add(none);
            await db.SaveChangesAsync();
            using var noBody = await session.Get(PathOf("lan", none.Id));
            var noneDetail = await AdminSession.Json(noBody);
            Assert.Equal(JsonValueKind.Null, noneDetail.GetProperty("body").ValueKind);
            Assert.Equal(JsonValueKind.Null, noneDetail.GetProperty("idempotencyKey").ValueKind);
            Assert.Empty(noneDetail.GetProperty("errors").EnumerateObject());
        }

        using var response = await session.Get(PathOf("lan", text.Id));

        Assert.Equal("this is {not json", (await AdminSession.Json(response)).GetProperty("body").GetString());
    }

    // JsonDocument takes 64 levels, and the answer wraps the body in an object of its own: a body at the limit must not make the detail a 500.
    [DbTheory]
    [InlineData(10)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(64)]
    public async Task A_body_nested_as_deep_as_json_allows_is_still_answered_in_the_detail(int depth)
    {
        var session = await SignedIn();
        var body = "{\"x\":" + new string('[', depth - 1) + "1" + new string(']', depth - 1) + "}";
        var row = await Seed(Site.Lan, body: body);

        using var response = await session.Get(PathOf("lan", row.Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var shown = (await AdminSession.Json(response)).GetProperty("body");

        // As JSON while it is shallow, and its own text as a string when it is not (the database writes jsonb with spaces): either way
        // what the customer sent can be read.
        Assert.True(
            shown.ValueKind == JsonValueKind.Object
            || (shown.ValueKind == JsonValueKind.String && shown.GetString()!.Replace(" ", string.Empty, StringComparison.Ordinal) == body),
            $"got {shown.ValueKind}");
    }

    [DbFact]
    public async Task A_refusal_of_the_other_site_unknown_ids_and_bad_routes_are_404s()
    {
        var session = await SignedIn();
        var row = await Seed(Site.Lan);

        foreach (var path in new[]
        {
            PathOf("car", row.Id),
            PathOf("lan", Guid.NewGuid()),
            PathOf("lan", Guid.Empty),
            PathOf("main", row.Id),
            PathOf("LAN", row.Id),
            PathOf("admin", row.Id),
            $"/api/admin/lan/offline-refusals/{row.Id:N}",
            $"/api/admin/lan/offline-refusals/{{{row.Id:D}}}",
            "/api/admin/lan/offline-refusals/not-a-guid",
            $"/api/admin/lan/offline-refusals/{row.Id:D}x",
        })
        {
            using var get = await session.Get(path);
            using var delete = await session.Send(HttpMethod.Delete, path, null, withToken: true);
            Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        }

        Assert.True(await Exists(Site.Lan, row.Id));
    }

    // ---- resolving ----

    [DbFact]
    public async Task Resolving_deletes_the_row_and_writes_an_audit_row_that_holds_no_personal_text()
    {
        var session = await SignedIn();
        var row = await Seed(Site.Lan, "Secret Person", "booking", 429);

        using var response = await session.Send(HttpMethod.Delete, PathOf("lan", row.Id), null, withToken: true);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.False(await Exists(Site.Lan, row.Id));
        await using var core = database.Core();
        var audit = await core.AuditLog.SingleAsync(a => a.Action == "offline-refusal-resolve" && a.EntityId == row.Id.ToString("D"));
        Assert.Equal("offline-refusal", audit.EntityType);
        Assert.Equal(Site.Lan, audit.Site);
        var data = JsonDocument.Parse(audit.Data).RootElement;
        Assert.Equal("booking", data.GetProperty("kind").GetString());
        Assert.Equal(429, data.GetProperty("status").GetInt32());
        Assert.Equal(2, data.EnumerateObject().Count());
        foreach (var secret in new[] { "Secret Person", row.Email!, "555", "12345678", row.IdempotencyKey! })
        {
            Assert.DoesNotContain(secret, audit.Data);
        }
    }

    [DbFact]
    public async Task Resolving_one_refusal_leaves_the_others_and_resolving_it_again_is_a_404_with_no_second_audit_row()
    {
        var session = await SignedIn();
        var row = await Seed(Site.Car);
        var other = await Seed(Site.Car);

        using var first = await session.Send(HttpMethod.Delete, PathOf("car", row.Id), null, withToken: true);
        using var second = await session.Send(HttpMethod.Delete, PathOf("car", row.Id), null, withToken: true);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.True(await Exists(Site.Car, other.Id));
        await using var core = database.Core();
        Assert.Equal(1, await core.AuditLog.CountAsync(a => a.Action == "offline-refusal-resolve" && a.EntityId == row.Id.ToString("D")));
    }

    [DbFact]
    public async Task Resolving_needs_only_an_admin_not_a_superadmin()
    {
        var session = await SignedIn(AdminRoles.Admin);
        var row = await Seed(Site.Lan);

        using var response = await session.Send(HttpMethod.Delete, PathOf("lan", row.Id), null, withToken: true);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [DbFact]
    public async Task Nothing_the_endpoints_read_can_touch_the_other_sites_table()
    {
        var session = await SignedIn();
        var lan = await Seed(Site.Lan, id: IdEndingWith("516273849a01"));
        var car = await Seed(Site.Car, id: IdEndingWith("516273849a01"));

        using var response = await session.Send(HttpMethod.Delete, PathOf("lan", lan.Id), null, withToken: true);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await Exists(Site.Lan, lan.Id));
        Assert.True(await Exists(Site.Car, car.Id));
    }
}
