using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The admin's consultation endpoints. The tests of a class share one database, so every test finds its own
// rows by a token of its own in the name (the list's search), and makes its own session (its own client address).
public class ConsultationAdminTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string List = "/api/admin/consultations";

    private static readonly DateTimeOffset Base = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly AdminHost host = new(database);

    public void Dispose() => host.Dispose();

    private static string Token() => $"zz{Guid.NewGuid():N}"[..14];

    private static string Path(string site, string number) => $"/api/admin/{site}/consultations/{number}";

    private async Task<(AdminSession Session, string Email)> SignedIn()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var response = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return (session, user.Email!);
    }

    private async Task<ConsultationRequest> Seed(
        Site site,
        string name,
        ConsultationStatus status = ConsultationStatus.New,
        DateTimeOffset? at = null,
        string? number = null,
        string? email = null,
        string? notes = null,
        string? details = null)
    {
        var request = new ConsultationRequest
        {
            RequestNumber = number ?? UniqueNumber.RandomEightDigits(),
            Name = name,
            Email = email ?? $"{Guid.NewGuid():N}@example.com",
            Phone = "(555) 123-4567",
            Status = status,
            AdminNotes = notes,
            Details = details ?? """{"squareFootage":"1,500-2,500","isp":"Cox","currentIssues":["Weak WiFi","Gone"],"interestedServices":["networking","cameras"],"interestedPackage":"foundation"}""",
            SourceIp = "192.0.2.1",
            UserAgent = "tests",
            CreatedAt = at ?? Base,
            UpdatedAt = at ?? Base,
        };
        if (site == Site.Lan)
        {
            await using var db = database.Lan();
            db.ConsultationRequests.Add(request);
            await db.SaveChangesAsync();
        }
        else
        {
            await using var db = database.Car();
            db.ConsultationRequests.Add(request);
            await db.SaveChangesAsync();
        }

        return request;
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FormsHost_Json(response);
    }

    private static Task<JsonElement> FormsHost_Json(HttpResponseMessage response) => AdminSession.Json(response);

    private static string[] Numbers(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("requestNumber").GetString()!)];

    private static string[] Sites(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("site").GetString()!)];

    private async Task<JsonElement> ListOf(AdminSession session, string query)
    {
        using var response = await session.Get($"{List}?{query}");
        return await Body(response);
    }

    private Task<HttpResponseMessage> Patch(AdminSession session, string site, string number, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Patch, Path(site, number), body, withToken);

    // The body of a save. `version` is the updatedAt the admin saw: the seeded rows' (Base) unless the test says another.
    private static JsonObject Move(string expected, string? status = null, string? notes = null, DateTimeOffset? version = null)
    {
        var body = new JsonObject { ["expectedStatus"] = expected, ["expectedUpdatedAt"] = (version ?? Base).ToString("O") };
        if (status is not null)
        {
            body["status"] = status;
        }

        if (notes is not null)
        {
            body["adminNotes"] = notes;
        }

        return body;
    }

    private async Task<List<AuditLogEntry>> AuditFor(string number)
    {
        await using var core = database.Core();
        return await core.AuditLog.Where(row => row.EntityType == "consultation" && row.EntityId == number).OrderBy(row => row.Id).ToListAsync();
    }

    // ---- who may call ----

    [DbFact]
    public async Task Signed_out_every_endpoint_is_a_401()
    {
        var session = host.NewSession();

        using var list = await session.Get(List);
        using var get = await session.Get(Path("lan", "12345678"));
        using var patch = await Patch(session, "lan", "12345678", Move("New", "Contacted"), withToken: false);

        await FormsHost.AssertProblem(list, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(get, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(patch, HttpStatusCode.Unauthorized);
    }

    [DbFact]
    public async Task A_patch_without_the_antiforgery_token_is_a_400_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await Patch(session, "lan", row.RequestNumber, Move("New", "Contacted"), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var read = database.Lan();
        Assert.Equal(ConsultationStatus.New, (await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id)).Status);
    }

    // ---- the list ----

    [DbFact]
    public async Task The_list_merges_both_sites_newest_first_and_tags_each_row()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var oldest = await Seed(Site.Lan, $"{token} oldest", at: Base.AddHours(1));
        var middle = await Seed(Site.Car, $"{token} middle", at: Base.AddHours(2));
        var newest = await Seed(Site.Lan, $"{token} newest", at: Base.AddHours(3));

        var list = await ListOf(session, $"q={token}");

        Assert.Equal([newest.RequestNumber, middle.RequestNumber, oldest.RequestNumber], Numbers(list));
        Assert.Equal(["lan", "car", "lan"], Sites(list));
        Assert.Equal(JsonValueKind.Null, list.GetProperty("next").ValueKind);
        var first = list.GetProperty("items")[0];
        Assert.Equal($"{token} newest", first.GetProperty("name").GetString());
        Assert.Equal("New", first.GetProperty("status").GetString());
        Assert.Equal(newest.Email, first.GetProperty("email").GetString());
        Assert.Equal("(555) 123-4567", first.GetProperty("phone").GetString());
        Assert.Equal(Base.AddHours(3), first.GetProperty("createdAt").GetDateTimeOffset());
        Assert.False(first.TryGetProperty("adminNotes", out _), "the list never carries the notes");
        Assert.False(first.TryGetProperty("details", out _));
    }

    [DbFact]
    public async Task The_site_filter_reads_one_site_only()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var lan = await Seed(Site.Lan, $"{token} a");
        var car = await Seed(Site.Car, $"{token} b");

        Assert.Equal([lan.RequestNumber], Numbers(await ListOf(session, $"q={token}&site=lan")));
        Assert.Equal([car.RequestNumber], Numbers(await ListOf(session, $"q={token}&site=car")));
    }

    [DbFact]
    public async Task The_status_filter_keeps_only_that_status()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        await Seed(Site.Lan, $"{token} a");
        var contacted = await Seed(Site.Car, $"{token} b", ConsultationStatus.Contacted);
        await Seed(Site.Lan, $"{token} c", ConsultationStatus.Closed);

        var list = await ListOf(session, $"q={token}&status=Contacted");

        Assert.Equal([contacted.RequestNumber], Numbers(list));
        Assert.Equal("Contacted", list.GetProperty("items")[0].GetProperty("status").GetString());
    }

    [DbFact]
    public async Task The_search_matches_name_email_and_request_number_in_any_case()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var byName = await Seed(Site.Lan, $"{token} Jane Doe");
        var byEmail = await Seed(Site.Car, "Someone Else", email: $"{token}.mail@Example.com");
        var byNumber = await Seed(Site.Lan, "Third Person");

        Assert.Equal([byName.RequestNumber], Numbers(await ListOf(session, $"q={token.ToUpperInvariant()}+jane")));
        Assert.Equal([byEmail.RequestNumber], Numbers(await ListOf(session, $"q={token.ToUpperInvariant()}.MAIL")));
        Assert.Contains(byNumber.RequestNumber, Numbers(await ListOf(session, $"q={byNumber.RequestNumber}")));
    }

    [DbFact]
    public async Task Wildcards_in_the_search_match_only_themselves()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var percent = await Seed(Site.Lan, $"{token} 100% sure");
        var other = await Seed(Site.Lan, $"{token} 100 sure");
        var underscore = await Seed(Site.Car, $"{token} a_b");
        var plain = await Seed(Site.Car, $"{token} axb");
        var backslash = await Seed(Site.Lan, $@"{token} c\d");
        var plainBackslash = await Seed(Site.Lan, $"{token} cd");

        Assert.Equal([percent.RequestNumber], Numbers(await ListOf(session, $"q={token}+100%25")));
        Assert.Equal([underscore.RequestNumber], Numbers(await ListOf(session, $"q={token}+a_b")));
        Assert.Equal([backslash.RequestNumber], Numbers(await ListOf(session, $"q={token}+c%5Cd")));

        // A search that is only a wildcard is a literal too: it does not list every row.
        Assert.Empty(Numbers(await ListOf(session, $"q={token}%25%25")));
        Assert.DoesNotContain(other.RequestNumber, Numbers(await ListOf(session, $"q=%25")));
        Assert.DoesNotContain(plain.RequestNumber, Numbers(await ListOf(session, "q=_")));
        Assert.DoesNotContain(plainBackslash.RequestNumber, Numbers(await ListOf(session, "q=%5C")));
    }

    [DbFact]
    public async Task A_search_with_no_match_is_an_empty_list_not_an_error()
    {
        var (session, _) = await SignedIn();

        var list = await ListOf(session, $"q={Token()}");

        Assert.Empty(list.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, list.GetProperty("next").ValueKind);
    }

    [DbFact]
    public async Task The_cursor_pages_through_both_sites_without_a_gap_or_a_repeat()
    {
        var (session, _) = await SignedIn();
        var token = Token();

        // Seven rows. Two pairs share a creation time: one pair within a site, one across the two sites.
        // Newest first; at one time, the sites in name order (car, lan), then the numbers high to low.
        await Seed(Site.Lan, $"{token} 1", at: Base.AddMinutes(7), number: "10000001");
        await Seed(Site.Car, $"{token} 2", at: Base.AddMinutes(6), number: "10000002");
        await Seed(Site.Lan, $"{token} 3", at: Base.AddMinutes(5), number: "10000003");
        await Seed(Site.Lan, $"{token} 4", at: Base.AddMinutes(5), number: "10000004");
        await Seed(Site.Car, $"{token} 5", at: Base.AddMinutes(5), number: "10000003");
        await Seed(Site.Car, $"{token} 6", at: Base.AddMinutes(2), number: "10000006");
        await Seed(Site.Lan, $"{token} 7", at: Base.AddMinutes(1), number: "10000007");
        var expected = await ListOf(session, $"q={token}&limit=100");
        Assert.Equal(
            ["lan/10000001", "car/10000002", "car/10000003", "lan/10000004", "lan/10000003", "car/10000006", "lan/10000007"],
            expected.GetProperty("items").EnumerateArray().Select(item => $"{item.GetProperty("site").GetString()}/{item.GetProperty("requestNumber").GetString()}"));

        foreach (var size in new[] { 1, 2, 3, 6 })
        {
            var seen = new List<string>();
            string? next = null;
            var pages = 0;
            do
            {
                var query = $"q={token}&limit={size}" + (next is null ? "" : $"&before={next}");
                var page = await ListOf(session, query);
                var items = page.GetProperty("items").EnumerateArray().ToList();
                Assert.InRange(items.Count, 1, size);
                seen.AddRange(items.Select(item => $"{item.GetProperty("site").GetString()}/{item.GetProperty("requestNumber").GetString()}"));
                next = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
                Assert.True(++pages <= 10, "the cursor never ends");
            }
            while (next is not null);

            Assert.Equal(
                expected.GetProperty("items").EnumerateArray().Select(item => $"{item.GetProperty("site").GetString()}/{item.GetProperty("requestNumber").GetString()}"),
                seen);
            Assert.Equal(7, seen.Distinct().Count());
        }

        // The cursor works with a site filter too.
        var carFirst = await ListOf(session, $"q={token}&site=car&limit=2");
        var carNext = carFirst.GetProperty("next").GetString();
        var carRest = await ListOf(session, $"q={token}&site=car&limit=2&before={carNext}");
        Assert.Equal(["car", "car"], Sites(carFirst));
        Assert.Equal(["car"], Sites(carRest));
        Assert.Equal(["10000002", "10000003"], Numbers(carFirst));
        Assert.Equal(["10000006"], Numbers(carRest));
    }

    [DbFact]
    public async Task A_full_last_page_has_no_next_cursor()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        await Seed(Site.Lan, $"{token} 1", at: Base.AddMinutes(1));
        await Seed(Site.Car, $"{token} 2", at: Base.AddMinutes(2));

        var page = await ListOf(session, $"q={token}&limit=2");

        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
    }

    [DbTheory]
    [InlineData("site=main", "site")]
    [InlineData("site=LAN", "site")]
    [InlineData("status=new", "status")]
    [InlineData("status=1", "status")]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=101", "limit")]
    [InlineData("limit=abc", "limit")]
    [InlineData("before=garbage", "before")]
    [InlineData("site=lan&site=car", "site")]
    public async Task A_bad_query_parameter_is_a_400_naming_it(string query, string key)
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get($"{List}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await AdminSession.Json(response);
        Assert.True(body.GetProperty("errors").TryGetProperty(key, out _), await response.Content.ReadAsStringAsync());
    }

    [DbFact]
    public async Task A_search_of_101_characters_or_with_a_null_character_is_a_400()
    {
        var (session, _) = await SignedIn();

        using var long_ = await session.Get($"{List}?q={new string('a', 101)}");
        using var nul = await session.Get($"{List}?q=a%00b");

        Assert.Equal(HttpStatusCode.BadRequest, long_.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nul.StatusCode);
    }

    // ---- the detail ----

    [DbFact]
    public async Task The_detail_has_every_field_the_customer_sent_with_labels_and_the_allowed_moves()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, $"{Token()} Jane", ConsultationStatus.Contacted, notes: "Call her Tuesday.");

        using var response = await session.Get(Path("lan", row.RequestNumber));

        var body = await Body(response);
        Assert.Equal("lan", body.GetProperty("site").GetString());
        Assert.Equal(row.RequestNumber, body.GetProperty("requestNumber").GetString());
        Assert.Equal(row.Name, body.GetProperty("name").GetString());
        Assert.Equal(row.Email, body.GetProperty("email").GetString());
        Assert.Equal("(555) 123-4567", body.GetProperty("phone").GetString());
        Assert.Equal("Contacted", body.GetProperty("status").GetString());
        Assert.Equal("Call her Tuesday.", body.GetProperty("adminNotes").GetString());
        Assert.Equal(Base, body.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(Base, body.GetProperty("updatedAt").GetDateTimeOffset());
        var details = body.GetProperty("details");
        Assert.Equal("1,500 - 2,500 sq ft", details.GetProperty("squareFootage").GetString());
        Assert.Equal("Cox", details.GetProperty("isp").GetString());
        // A value that is no longer in the contract is shown as stored.
        Assert.Equal(["Weak WiFi", "Gone"], details.GetProperty("currentIssues").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["Networking", "Cameras"], details.GetProperty("interestedServices").EnumerateArray().Select(x => x.GetString()));
        Assert.StartsWith("Foundation Network", details.GetProperty("interestedPackage").GetString());
        Assert.Equal(
            ConsultationWorkflow.AllowedFrom(ConsultationStatus.Contacted).Select(x => x.ToString()),
            body.GetProperty("allowedStatuses").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    private const string CarDetails = """{"vehicle":{"year":2019,"make":"Ford","model":"F-150","trim":"XLT"},"interestedServices":["car-audio","remote-start","gone"],"message":"Two subs <b>please</b>"}""";

    [DbFact]
    public async Task A_car_detail_comes_from_the_car_schema_with_the_vehicle_labels_and_message_and_no_lan_fields()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, $"{Token()} Carl", details: CarDetails);

        using var response = await session.Get(Path("car", row.RequestNumber));

        var body = await Body(response);
        Assert.Equal("car", body.GetProperty("site").GetString());
        var details = body.GetProperty("details");
        var car = details.GetProperty("car");
        Assert.Equal(2019, car.GetProperty("vehicle").GetProperty("year").GetInt32());
        Assert.Equal("Ford", car.GetProperty("vehicle").GetProperty("make").GetString());
        Assert.Equal("F-150", car.GetProperty("vehicle").GetProperty("model").GetString());
        Assert.Equal("XLT", car.GetProperty("vehicle").GetProperty("trim").GetString());
        // The contract's labels; a value it does not list is shown as stored.
        Assert.Equal(["Car audio", "Remote start", "gone"], car.GetProperty("interestedServices").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("Two subs <b>please</b>", car.GetProperty("message").GetString());

        // The lan-only parts are null or empty, as the page's parser reads them.
        Assert.Equal(JsonValueKind.Null, details.GetProperty("squareFootage").ValueKind);
        Assert.Equal(JsonValueKind.Null, details.GetProperty("isp").ValueKind);
        Assert.Equal(JsonValueKind.Null, details.GetProperty("interestedPackage").ValueKind);
        Assert.Empty(details.GetProperty("currentIssues").EnumerateArray());
        Assert.Empty(details.GetProperty("interestedServices").EnumerateArray());
    }

    [DbFact]
    public async Task A_lan_detail_has_no_car_part_and_a_car_record_is_read_by_its_site_not_by_its_shape()
    {
        var (session, _) = await SignedIn();
        var lan = await Seed(Site.Lan, $"{Token()} Jane");
        var lanWithCar = await Seed(Site.Lan, $"{Token()} Jane", details: CarDetails);
        var carWithLan = await Seed(Site.Car, $"{Token()} Carl");

        var lanBody = await Body(await session.Get(Path("lan", lan.RequestNumber)));
        var lanCar = await Body(await session.Get(Path("lan", lanWithCar.RequestNumber)));
        var carLan = await Body(await session.Get(Path("car", carWithLan.RequestNumber)));

        Assert.Equal(JsonValueKind.Null, lanBody.GetProperty("details").GetProperty("car").ValueKind);
        Assert.Equal(JsonValueKind.Null, lanCar.GetProperty("details").GetProperty("car").ValueKind);
        Assert.Equal(JsonValueKind.Null, carLan.GetProperty("details").GetProperty("squareFootage").ValueKind);
        Assert.Equal(JsonValueKind.Null, carLan.GetProperty("details").GetProperty("car").GetProperty("vehicle").ValueKind);
    }

    [DbFact]
    public async Task Car_details_that_are_not_the_expected_json_show_nothing_instead_of_failing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, $"{Token()} Carl", details: """{"vehicle":"oops","interestedServices":{"a":1}}""");

        using var response = await session.Get(Path("car", row.RequestNumber));

        var car = (await Body(response)).GetProperty("details").GetProperty("car");
        Assert.Equal(JsonValueKind.Null, car.GetProperty("vehicle").ValueKind);
        Assert.Empty(car.GetProperty("interestedServices").EnumerateArray());
    }

    [DbFact]
    public async Task A_number_that_exists_only_on_the_other_site_is_a_404()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await session.Get(Path("car", row.RequestNumber));

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }

    [DbTheory]
    [InlineData("main", "12345678")]
    [InlineData("dev", "12345678")]
    [InlineData("LAN", "12345678")]
    [InlineData("lan", "1234567")]
    [InlineData("lan", "123456789")]
    [InlineData("lan", "1234567a")]
    [InlineData("lan", "00000000")]
    [InlineData("lan", "%2512345%25")]
    public async Task An_unknown_site_a_malformed_number_or_a_missing_request_is_a_404(string site, string number)
    {
        var (session, _) = await SignedIn();

        using var get = await session.Get(Path(site, number));
        using var patch = await Patch(session, site, number, Move("New", "Contacted"));

        await FormsHost.AssertProblem(get, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(patch, HttpStatusCode.NotFound);
    }

    // ---- the update ----

    [DbFact]
    public async Task A_move_changes_the_status_sets_updated_at_audits_it_and_answers_with_the_new_detail()
    {
        var (session, email) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await Patch(session, "lan", row.RequestNumber, Move("New", "Contacted"));

        var body = await Body(response);
        Assert.Equal("Contacted", body.GetProperty("status").GetString());
        Assert.Equal(
            ConsultationWorkflow.AllowedFrom(ConsultationStatus.Contacted).Select(x => x.ToString()),
            body.GetProperty("allowedStatuses").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(host.Time.GetUtcNow(), body.GetProperty("updatedAt").GetDateTimeOffset());

        await using var read = database.Lan();
        var stored = await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id);
        Assert.Equal(ConsultationStatus.Contacted, stored.Status);
        Assert.Equal(host.Time.GetUtcNow(), stored.UpdatedAt);
        Assert.Null(stored.AdminNotes);

        var audit = Assert.Single(await AuditFor(row.RequestNumber));
        Assert.Equal(AuditActions.ConsultationUpdate, audit.Action);
        Assert.Equal(Site.Lan, audit.Site);
        Assert.Equal("consultation", audit.EntityType);
        Assert.Equal(email, audit.Actor);
        Assert.Equal(session.Client, audit.Ip);
        Assert.Equal(host.Time.GetUtcNow(), audit.At);
        var data = JsonDocument.Parse(audit.Data).RootElement;
        Assert.Equal("New", data.GetProperty("from").GetString());
        Assert.Equal("Contacted", data.GetProperty("to").GetString());
        Assert.False(data.GetProperty("notesChanged").GetBoolean());
    }

    [DbFact]
    public async Task Notes_are_saved_with_or_without_a_move_and_never_reach_the_audit_row()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, Token());
        const string secret = "Customer's gate code is 4417, call after six.";

        using var notesOnly = await Patch(session, "car", row.RequestNumber, Move("New", notes: $"  {secret}  "));
        var first = await Body(notesOnly);
        using var both = await Patch(session, "car", row.RequestNumber, Move("New", "Contacted", secret + " Also: email.", first.GetProperty("updatedAt").GetDateTimeOffset()));
        var second = await Body(both);

        Assert.Equal(secret, first.GetProperty("adminNotes").GetString());
        Assert.Equal("New", first.GetProperty("status").GetString());
        Assert.Equal(secret + " Also: email.", second.GetProperty("adminNotes").GetString());
        Assert.Equal("Contacted", second.GetProperty("status").GetString());

        var audits = await AuditFor(row.RequestNumber);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, audit =>
        {
            Assert.Equal(Site.Car, audit.Site);
            Assert.DoesNotContain("4417", audit.Data, StringComparison.Ordinal);
            Assert.True(JsonDocument.Parse(audit.Data).RootElement.GetProperty("notesChanged").GetBoolean());
        });
        var notesOnlyData = JsonDocument.Parse(audits[0].Data).RootElement;
        Assert.Equal("New", notesOnlyData.GetProperty("from").GetString());
        Assert.Equal("New", notesOnlyData.GetProperty("to").GetString());
        Assert.DoesNotContain(host.Forms.Logs.Lines, line => line.Message.Contains("4417", StringComparison.Ordinal));
    }

    [DbFact]
    public async Task Blank_notes_clear_them_and_a_move_without_notes_keeps_them()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), notes: "keep me");

        using var moved = await Patch(session, "lan", row.RequestNumber, Move("New", "Contacted"));
        var movedBody = await Body(moved);
        Assert.Equal("keep me", movedBody.GetProperty("adminNotes").GetString());

        using var cleared = await Patch(session, "lan", row.RequestNumber, Move("Contacted", notes: "   ", version: movedBody.GetProperty("updatedAt").GetDateTimeOffset()));
        Assert.Equal(JsonValueKind.Null, (await Body(cleared)).GetProperty("adminNotes").ValueKind);
    }

    [DbFact]
    public async Task A_lan_update_never_touches_the_car_row_with_the_same_number()
    {
        var (session, _) = await SignedIn();
        var name = Token();
        var lan = await Seed(Site.Lan, name, number: "55550001");
        var car = await Seed(Site.Car, name, number: "55550001");

        using var response = await Patch(session, "lan", "55550001", Move("New", "Closed", "lan only"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var lanRead = database.Lan();
        await using var carRead = database.Car();
        var lanRow = await lanRead.ConsultationRequests.SingleAsync(x => x.Id == lan.Id);
        var carRow = await carRead.ConsultationRequests.SingleAsync(x => x.Id == car.Id);
        Assert.Equal(ConsultationStatus.Closed, lanRow.Status);
        Assert.Equal(ConsultationStatus.New, carRow.Status);
        Assert.Null(carRow.AdminNotes);
        Assert.Equal(Base, carRow.UpdatedAt);
        Assert.Equal(Site.Lan, Assert.Single(await AuditFor("55550001")).Site);

        // And the car one is reached only by its own site in the route.
        using var carGet = await session.Get(Path("car", "55550001"));
        Assert.Equal("New", (await Body(carGet)).GetProperty("status").GetString());
    }

    [DbTheory]
    [InlineData(ConsultationStatus.Quoted, "New")]
    [InlineData(ConsultationStatus.Booked, "Contacted")]
    [InlineData(ConsultationStatus.Closed, "Quoted")]
    [InlineData(ConsultationStatus.Completed, "Closed")]
    [InlineData(ConsultationStatus.Completed, "Booked")]
    [InlineData(ConsultationStatus.Quoted, "Contacted")]
    public async Task A_move_the_workflow_does_not_allow_is_a_409_with_a_sentence_and_changes_nothing(ConsultationStatus from, string to)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), from);

        using var response = await Patch(session, "lan", row.RequestNumber, Move(from.ToString(), to, "must not be saved"));

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Contains(from.ToString(), problem.GetProperty("detail").GetString());
        await using var read = database.Lan();
        var stored = await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id);
        Assert.Equal(from, stored.Status);
        Assert.Null(stored.AdminNotes);
        Assert.Empty(await AuditFor(row.RequestNumber));
    }

    [DbFact]
    public async Task A_request_moved_since_it_was_opened_is_a_409_to_reload_and_nothing_is_written()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), ConsultationStatus.Contacted);

        using var response = await Patch(session, "lan", row.RequestNumber, Move("New", "Closed", "late note"));

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Equal("This request changed since you opened it; reload it.", problem.GetProperty("detail").GetString());
        await using var read = database.Lan();
        var stored = await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id);
        Assert.Equal(ConsultationStatus.Contacted, stored.Status);
        Assert.Null(stored.AdminNotes);
        Assert.Empty(await AuditFor(row.RequestNumber));
    }

    [DbFact]
    public async Task Two_admins_moving_one_request_at_once_get_one_200_and_one_409()
    {
        var (first, _) = await SignedIn();
        var (second, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        var results = await Task.WhenAll(
            Patch(first, "lan", row.RequestNumber, Move("New", "Contacted")),
            Patch(second, "lan", row.RequestNumber, Move("New", "Closed")));

        var codes = results.Select(r => r.StatusCode).Order().ToList();
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], codes);
        var winner = results.Single(r => r.StatusCode == HttpStatusCode.OK);
        var won = (await AdminSession.Json(winner)).GetProperty("status").GetString();
        await using var read = database.Lan();
        Assert.Equal(won, (await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id)).Status.ToString());
        Assert.Single(await AuditFor(row.RequestNumber));
    }

    [DbFact]
    public async Task Two_admins_saving_notes_at_the_same_status_get_one_200_and_one_409_and_the_loser_does_not_overwrite()
    {
        var (first, _) = await SignedIn();
        var (second, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        // Both opened the request at the same version and the same status; neither moves it.
        var results = await Task.WhenAll(
            Patch(first, "lan", row.RequestNumber, Move("New", notes: "first admin's note")),
            Patch(second, "lan", row.RequestNumber, Move("New", notes: "second admin's note")));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order().ToList());
        var winner = results.Single(r => r.StatusCode == HttpStatusCode.OK);
        var loser = results.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        var problem = await FormsHost.AssertProblem(loser, HttpStatusCode.Conflict);
        Assert.Equal("This request changed since you opened it; reload it.", problem.GetProperty("detail").GetString());
        var kept = (await AdminSession.Json(winner)).GetProperty("adminNotes").GetString();
        await using var read = database.Lan();
        Assert.Equal(kept, (await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id)).AdminNotes);
        Assert.Single(await AuditFor(row.RequestNumber));
    }

    [DbFact]
    public async Task A_save_made_on_an_older_version_is_a_409_even_at_the_same_status_and_a_save_on_the_new_one_works()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var first = await Patch(session, "lan", row.RequestNumber, Move("New", notes: "first"));
        var version = (await Body(first)).GetProperty("updatedAt").GetDateTimeOffset();
        Assert.NotEqual(Base, version);

        // The same status, but the version from before the first save.
        using var stale = await Patch(session, "lan", row.RequestNumber, Move("New", notes: "overwrites"));
        var problem = await FormsHost.AssertProblem(stale, HttpStatusCode.Conflict);
        Assert.Equal("This request changed since you opened it; reload it.", problem.GetProperty("detail").GetString());
        await using (var read = database.Lan())
        {
            Assert.Equal("first", (await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id)).AdminNotes);
        }

        using var fresh = await Patch(session, "lan", row.RequestNumber, Move("New", notes: "second", version: version));
        Assert.Equal("second", (await Body(fresh)).GetProperty("adminNotes").GetString());
    }

    [DbFact]
    public async Task Every_save_moves_the_version_even_when_the_clock_has_not()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var first = await Patch(session, "lan", row.RequestNumber, Move("New", notes: "one"));
        var one = (await Body(first)).GetProperty("updatedAt").GetDateTimeOffset();
        using var second = await Patch(session, "lan", row.RequestNumber, Move("New", notes: "two", version: one));
        var two = (await Body(second)).GetProperty("updatedAt").GetDateTimeOffset();

        // The test clock is frozen: the version is stepped, so the first admin's copy is stale again.
        Assert.True(two > one);
    }

    [DbFact]
    public async Task Saving_the_same_status_with_the_same_notes_is_a_409_nothing_to_change()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), notes: "same");

        using var sameStatus = await Patch(session, "lan", row.RequestNumber, Move("New", "New"));
        using var sameBoth = await Patch(session, "lan", row.RequestNumber, Move("New", "New", "same"));
        using var sameNotes = await Patch(session, "lan", row.RequestNumber, Move("New", notes: "same"));

        await FormsHost.AssertProblem(sameStatus, HttpStatusCode.Conflict);
        await FormsHost.AssertProblem(sameBoth, HttpStatusCode.Conflict);
        await FormsHost.AssertProblem(sameNotes, HttpStatusCode.Conflict);
        Assert.Empty(await AuditFor(row.RequestNumber));
    }

    [DbFact]
    public async Task The_same_status_with_new_notes_is_allowed()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), ConsultationStatus.Booked);

        using var response = await Patch(session, "lan", row.RequestNumber, Move("Booked", "Booked", "installer: Sam"));

        Assert.Equal("installer: Sam", (await Body(response)).GetProperty("adminNotes").GetString());
    }

    [DbFact]
    public async Task A_closed_request_can_be_reopened_and_a_completed_one_has_no_moves()
    {
        var (session, _) = await SignedIn();
        var closed = await Seed(Site.Lan, Token(), ConsultationStatus.Closed);
        var completed = await Seed(Site.Lan, Token(), ConsultationStatus.Completed);

        using var reopen = await Patch(session, "lan", closed.RequestNumber, Move("Closed", "New"));
        using var detail = await session.Get(Path("lan", completed.RequestNumber));

        Assert.Equal("New", (await Body(reopen)).GetProperty("status").GetString());
        Assert.Empty((await Body(detail)).GetProperty("allowedStatuses").EnumerateArray());
    }

    [DbTheory]
    [InlineData("""{"expectedStatus":"New","status":"contacted"}""", "status")]
    [InlineData("""{"expectedStatus":"New","status":"Pending"}""", "status")]
    [InlineData("""{"expectedStatus":"New","status":""}""", "status")]
    [InlineData("""{"expectedStatus":"New","status":"1"}""", "status")]
    [InlineData("""{"status":"Contacted"}""", "expectedStatus")]
    [InlineData("""{"expectedStatus":"new","status":"Contacted"}""", "expectedStatus")]
    [InlineData("""{"expectedStatus":"New"}""", "body")]
    [InlineData("""{}""", "expectedStatus")]
    [InlineData("""{"expectedStatus":"New","adminNotes":"a\u0000b"}""", "adminNotes")]
    [InlineData("""{"expectedStatus":"New","status":5}""", "status")]
    [InlineData("""{"expectedStatus":"New","adminNotes":["x"]}""", "adminNotes")]
    [InlineData("""{"expectedStatus":"New","status":"Contacted"}""", "expectedUpdatedAt")]
    [InlineData("""{"expectedStatus":"New","status":"Contacted","expectedUpdatedAt":"yesterday"}""", "expectedUpdatedAt")]
    [InlineData("""{"expectedStatus":"New","status":"Contacted","expectedUpdatedAt":5}""", "expectedUpdatedAt")]
    public async Task A_bad_body_is_a_400_naming_the_field(string json, string key)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await Patch(session, "lan", row.RequestNumber, JsonNode.Parse(json));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await AdminSession.Json(response);
        Assert.True(body.GetProperty("errors").TryGetProperty(key, out _), await response.Content.ReadAsStringAsync());
        await using var read = database.Lan();
        Assert.Equal(ConsultationStatus.New, (await read.ConsultationRequests.SingleAsync(x => x.Id == row.Id)).Status);
    }

    [DbFact]
    public async Task A_body_that_is_not_json_or_not_an_object_is_a_400()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        foreach (var text in new[] { "not json", "[]", "null", "\"New\"" })
        {
            using var response = await session.Send(
                HttpMethod.Patch,
                Path("lan", row.RequestNumber),
                body: null,
                withToken: true,
                configure: request => request.Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [DbFact]
    public async Task Notes_of_4000_characters_are_saved_and_4001_are_a_400()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var tooLong = await Patch(session, "lan", row.RequestNumber, Move("New", notes: new string('n', 4001)));
        using var ok = await Patch(session, "lan", row.RequestNumber, Move("New", notes: new string('n', 4000)));

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(4000, (await Body(ok)).GetProperty("adminNotes").GetString()!.Length);
    }
}
