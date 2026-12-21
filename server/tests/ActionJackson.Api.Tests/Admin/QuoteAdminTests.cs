using System.Globalization;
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

// The admin's quote endpoints: the list, the detail, the status moves and the builder. The tests of a class share
// one database, so every test finds its own rows by a token of its own in the name (the list's search), makes its own
// session (its own client address), and never changes what the other tests read (the seeded catalog and labor rate:
// QuoteAdminEnvironmentTests has the tests that do).
public class QuoteAdminTests(SharedAdminHost shared) : IClassFixture<SharedAdminHost>
{
    private const string List = "/api/admin/quotes";

    private static readonly DateTimeOffset Base = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private TestDatabase database => shared.Database;

    private AdminHost host => shared.Host!;

    private static string Token() => $"zz{Guid.NewGuid():N}"[..14];

    private static string Path(string site, string number) => $"/api/admin/{site}/quotes/{number}";

    private async Task<(AdminSession Session, string Email)> SignedIn()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var response = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return (session, user.Email!);
    }

    private BusinessDbContext Open(Site site) => site == Site.Lan ? database.Lan() : database.Car();

    private sealed record Seeded(Guid Id, Guid CustomerId, string Number, string Name, string Email, DateTimeOffset UpdatedAt);

    // A quote of its own with `lines` generic lines of 10.00 each (a subtotal, total and deposit that follow from them).
    private async Task<Seeded> Seed(
        Site site,
        string name,
        QuoteStatus status = QuoteStatus.Pending,
        string kind = QuoteKinds.DropsOnly,
        DateTimeOffset? at = null,
        string? number = null,
        string? email = null,
        int lines = 0,
        string? details = null,
        decimal deposit = 0m,
        string? customerPhone = "(555) 123-4567",
        QuoteLine? extraLine = null)
    {
        await using var db = Open(site);
        var customer = new Customer { Name = name, Email = email ?? $"{Guid.NewGuid():N}@example.com", Phone = customerPhone };
        var quote = new Quote
        {
            QuoteNumber = number ?? UniqueNumber.RandomEightDigits(),
            CustomerId = customer.Id,
            Status = status,
            Kind = kind,
            Subtotal = lines * 10m,
            Total = lines * 10m,
            Deposit = deposit,
            Details = details ?? """{"customer":{"name":"typed"},"address":{"street":"12 Main St","city":"Springfield","state":"IL","zip":"62704"},"homeInfo":{"homeAge":"1980-2000","stories":2,"atticAccess":"Walk-in attic","hasMediaPanel":false,"hasCrawlspaceOrBasement":true},"centralization":"media-panel","sourceIp":"203.0.113.9","userAgent":"secret-agent"}""",
            CreatedAt = at ?? Base,
            UpdatedAt = at ?? Base,
        };
        for (var i = 0; i < lines; i++)
        {
            quote.Lines.Add(new QuoteLine
            {
                Description = $"Line {i}",
                Quantity = 1m,
                UnitPrice = 10m,
                LineTotal = 10m,
                SortOrder = i,
            });
        }

        if (extraLine is not null)
        {
            extraLine.SortOrder = quote.Lines.Count;
            quote.Lines.Add(extraLine);
        }

        db.Customers.Add(customer);
        db.Quotes.Add(quote);
        await db.SaveChangesAsync();
        return new Seeded(quote.Id, customer.Id, quote.QuoteNumber, name, customer.Email, quote.UpdatedAt);
    }

    private async Task<Guid> CatalogId(Site site, string code)
    {
        await using var db = Open(site);
        return await db.CatalogItems.Where(item => item.Code == code).Select(item => item.Id).SingleAsync();
    }

    // An item of its own in the site's catalog (a code that nothing else uses).
    private async Task<Guid> NewItem(
        Site site,
        decimal price,
        bool active = true,
        CatalogUnitType unit = CatalogUnitType.PerUnit,
        string? code = null)
    {
        await using var db = Open(site);
        var item = new CatalogItem
        {
            Code = code ?? $"T-{Guid.NewGuid():N}"[..16].ToUpperInvariant(),
            Name = $"Test item {Guid.NewGuid():N}"[..20],
            Description = "for a test",
            Category = "Tests",
            UnitType = unit,
            UnitLabel = "each",
            Price = price,
            IsActive = active,
            SortOrder = 9000,
        };
        db.CatalogItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await AdminSession.Json(response);
    }

    private static string[] Numbers(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("quoteNumber").GetString()!)];

    private static string[] Sites(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("site").GetString()!)];

    private async Task<JsonElement> ListOf(AdminSession session, string query)
    {
        using var response = await session.Get($"{List}?{query}");
        return await Body(response);
    }

    private static Task<HttpResponseMessage> Patch(AdminSession session, string site, string number, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Patch, Path(site, number), body, withToken);

    private static Task<HttpResponseMessage> Put(AdminSession session, string site, string number, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Put, $"{Path(site, number)}/lines", body, withToken);

    private static Task<HttpResponseMessage> Calculate(AdminSession session, string site, string number, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Post, $"{Path(site, number)}/calculate", body, withToken);

    // The body of a move. `version` is the updatedAt the admin saw: the seeded rows' (Base) unless the test says another.
    private static JsonObject Move(string expected, string? status, DateTimeOffset? version = null) => new()
    {
        ["expectedStatus"] = expected,
        ["expectedUpdatedAt"] = (version ?? Base).ToString("O"),
        ["status"] = status,
    };

    // The body of a save of lines.
    private static JsonObject Save(string expected, decimal discount, DateTimeOffset? version = null, params JsonNode[] lines) => new()
    {
        ["expectedStatus"] = expected,
        ["expectedUpdatedAt"] = (version ?? Base).ToString("O"),
        ["discountPercent"] = discount,
        ["lines"] = new JsonArray(lines),
    };

    // The body of a calculation: no version.
    private static JsonObject Priced(decimal discount, params JsonNode[] lines) => new()
    {
        ["discountPercent"] = discount,
        ["lines"] = new JsonArray(lines),
    };

    private static JsonObject Cat(Guid id, decimal quantity) => new() { ["catalogItemId"] = id.ToString(), ["quantity"] = quantity };

    private static JsonObject Labor(string description, decimal hours) =>
        new() { ["labor"] = new JsonObject { ["description"] = description, ["hours"] = hours } };

    private static JsonObject Equipment(string description, decimal quantity, decimal unitCost) =>
        new() { ["equipment"] = new JsonObject { ["description"] = description, ["quantity"] = quantity, ["unitCost"] = unitCost } };

    private async Task<List<AuditLogEntry>> AuditFor(string number)
    {
        await using var core = database.Core();
        return await core.AuditLog.Where(row => row.EntityType == "quote" && row.EntityId == number).OrderBy(row => row.Id).ToListAsync();
    }

    private async Task<(QuoteStatus Status, DateTimeOffset UpdatedAt)> StoredQuote(Site site, Guid id)
    {
        await using var db = Open(site);
        var row = await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == id);
        return (row.Status, row.UpdatedAt);
    }

    private async Task<List<QuoteLine>> StoredLines(Site site, Guid id)
    {
        await using var db = Open(site);
        return await db.QuoteLines.AsNoTracking().Where(line => line.QuoteId == id).OrderBy(line => line.SortOrder).ToListAsync();
    }

    private static decimal Number(JsonElement element, string name) => element.GetProperty(name).GetDecimal();

    // ---- who may call ----

    [DbFact]
    public async Task Signed_out_every_endpoint_is_a_401()
    {
        var session = host.NewSession();

        using var list = await session.Get(List);
        using var builder = await session.Get($"{Path("lan", "builder")}");
        using var get = await session.Get(Path("lan", "12345678"));
        using var patch = await Patch(session, "lan", "12345678", Move("Pending", "Reviewed"), withToken: false);
        using var calculate = await Calculate(session, "lan", "12345678", Priced(0), withToken: false);
        using var put = await Put(session, "lan", "12345678", Save("Pending", 0), withToken: false);

        foreach (var response in new[] { list, builder, get, patch, calculate, put })
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.Unauthorized);
        }
    }

    [DbFact]
    public async Task A_write_without_the_antiforgery_token_is_a_400_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);

        using var patch = await Patch(session, "lan", row.Number, Move("Pending", "Reviewed"), withToken: false);
        using var put = await Put(session, "lan", row.Number, Save("Pending", 0), withToken: false);
        using var calculate = await Calculate(session, "lan", row.Number, Priced(0), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, calculate.StatusCode);
        Assert.Equal((QuoteStatus.Pending, Base), await StoredQuote(Site.Lan, row.Id));
        Assert.Single(await StoredLines(Site.Lan, row.Id));
    }

    // ---- the list ----

    [DbFact]
    public async Task The_list_merges_both_sites_newest_first_and_tags_each_row()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var oldest = await Seed(Site.Lan, $"{token} oldest", at: Base.AddHours(1), lines: 2, deposit: 20m);
        var middle = await Seed(Site.Car, $"{token} middle", QuoteStatus.Approved, at: Base.AddHours(2));
        var newest = await Seed(Site.Lan, $"{token} newest", at: Base.AddHours(3), kind: QuoteKinds.WholeHome, deposit: 200m);

        var list = await ListOf(session, $"q={token}");

        Assert.Equal([newest.Number, middle.Number, oldest.Number], Numbers(list));
        Assert.Equal(["lan", "car", "lan"], Sites(list));
        Assert.Equal(JsonValueKind.Null, list.GetProperty("next").ValueKind);
        var first = list.GetProperty("items")[0];
        Assert.Equal($"{token} newest", first.GetProperty("customerName").GetString());
        Assert.Equal("Pending", first.GetProperty("status").GetString());
        Assert.Equal("whole-home", first.GetProperty("kind").GetString());
        Assert.Equal(0m, Number(first, "total"));
        Assert.Equal(200m, Number(first, "deposit"));
        Assert.False(first.GetProperty("priced").GetBoolean(), "a quote with no lines is not priced, whatever its total says");
        Assert.Equal(Base.AddHours(3), first.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(Base.AddHours(3), first.GetProperty("updatedAt").GetDateTimeOffset());
        var last = list.GetProperty("items")[2];
        Assert.True(last.GetProperty("priced").GetBoolean());
        Assert.Equal(20m, Number(last, "total"));
        Assert.False(last.TryGetProperty("lines", out _), "the list never carries the lines");
        Assert.False(last.TryGetProperty("details", out _));
    }

    [DbFact]
    public async Task The_site_filter_reads_one_site_only()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var lan = await Seed(Site.Lan, $"{token} a");
        var car = await Seed(Site.Car, $"{token} b");

        Assert.Equal([lan.Number], Numbers(await ListOf(session, $"q={token}&site=lan")));
        Assert.Equal([car.Number], Numbers(await ListOf(session, $"q={token}&site=car")));
    }

    [DbFact]
    public async Task The_status_filter_keeps_only_that_status()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        await Seed(Site.Lan, $"{token} a");
        var reviewed = await Seed(Site.Car, $"{token} b", QuoteStatus.Reviewed);
        await Seed(Site.Lan, $"{token} c", QuoteStatus.Rejected);

        var list = await ListOf(session, $"q={token}&status=Reviewed");

        Assert.Equal([reviewed.Number], Numbers(list));
        Assert.Equal("Reviewed", list.GetProperty("items")[0].GetProperty("status").GetString());
    }

    [DbFact]
    public async Task The_search_matches_name_email_and_quote_number_in_any_case()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var byName = await Seed(Site.Lan, $"{token} Jane Doe");
        var byEmail = await Seed(Site.Car, "Someone Else", email: $"{token}.mail@Example.com");
        var byNumber = await Seed(Site.Lan, "Third Person");

        Assert.Equal([byName.Number], Numbers(await ListOf(session, $"q={token.ToUpperInvariant()}+jane")));
        Assert.Equal([byEmail.Number], Numbers(await ListOf(session, $"q={token.ToUpperInvariant()}.MAIL")));
        Assert.Contains(byNumber.Number, Numbers(await ListOf(session, $"q={byNumber.Number}")));
    }

    [DbFact]
    public async Task Wildcards_in_the_search_match_only_themselves()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var percent = await Seed(Site.Lan, $"{token} 100% sure");
        var other = await Seed(Site.Lan, $"{token} 100 sure");
        var underscore = await Seed(Site.Car, $"{token} a_b");
        await Seed(Site.Car, $"{token} axb");
        var backslash = await Seed(Site.Lan, $@"{token} c\d");
        await Seed(Site.Lan, $"{token} cd");

        Assert.Equal([percent.Number], Numbers(await ListOf(session, $"q={token}+100%25")));
        Assert.Equal([underscore.Number], Numbers(await ListOf(session, $"q={token}+a_b")));
        Assert.Equal([backslash.Number], Numbers(await ListOf(session, $"q={token}+c%5Cd")));
        Assert.Empty(Numbers(await ListOf(session, $"q={token}%25%25")));
        // Bounded by the token, so the page cannot hide a row that a left-unescaped % would let in.
        Assert.DoesNotContain(other.Number, Numbers(await ListOf(session, $"q={token}+%25")));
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
        await Seed(Site.Lan, $"{token} 1", at: Base.AddMinutes(7), number: "20000001");
        await Seed(Site.Car, $"{token} 2", at: Base.AddMinutes(6), number: "20000002");
        await Seed(Site.Lan, $"{token} 3", at: Base.AddMinutes(5), number: "20000003");
        await Seed(Site.Lan, $"{token} 4", at: Base.AddMinutes(5), number: "20000004");
        await Seed(Site.Car, $"{token} 5", at: Base.AddMinutes(5), number: "20000003");
        await Seed(Site.Car, $"{token} 6", at: Base.AddMinutes(2), number: "20000006");
        await Seed(Site.Lan, $"{token} 7", at: Base.AddMinutes(1), number: "20000007");

        string[] Keys(JsonElement page) =>
            [.. page.GetProperty("items").EnumerateArray().Select(item => $"{item.GetProperty("site").GetString()}/{item.GetProperty("quoteNumber").GetString()}")];

        var expected = Keys(await ListOf(session, $"q={token}&limit=100"));
        Assert.Equal(
            ["lan/20000001", "car/20000002", "car/20000003", "lan/20000004", "lan/20000003", "car/20000006", "lan/20000007"],
            expected);

        foreach (var size in new[] { 1, 2, 3, 6 })
        {
            var seen = new List<string>();
            string? next = null;
            var pages = 0;
            do
            {
                var page = await ListOf(session, $"q={token}&limit={size}" + (next is null ? "" : $"&before={next}"));
                var keys = Keys(page);
                Assert.InRange(keys.Length, 1, size);
                seen.AddRange(keys);
                next = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
                Assert.True(++pages <= 10, "the cursor never ends");
            }
            while (next is not null);

            Assert.Equal(expected, seen);
        }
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
    [InlineData("status=pending", "status")]
    [InlineData("status=New", "status")]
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
    public async Task A_tampered_cursor_is_a_400()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        await Seed(Site.Lan, $"{token} 1", at: Base.AddMinutes(1));
        await Seed(Site.Lan, $"{token} 2", at: Base.AddMinutes(2));
        var next = (await ListOf(session, $"q={token}&limit=1")).GetProperty("next").GetString()!;

        using var response = await session.Get($"{List}?q={token}&before={next}x");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- the detail ----

    [DbFact]
    public async Task The_detail_has_the_customer_the_request_the_lines_the_amounts_and_the_allowed_moves()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, $"{Token()} Jane", QuoteStatus.Reviewed, lines: 2, deposit: 20m);
        await using (var db = database.Lan())
        {
            await db.Quotes.Where(q => q.Id == row.Id).ExecuteUpdateAsync(set => set
                .SetProperty(q => q.DiscountPercent, 10m)
                .SetProperty(q => q.Subtotal, 20m)
                .SetProperty(q => q.Total, 18m));
        }

        using var response = await session.Get(Path("lan", row.Number));

        var body = await Body(response);
        Assert.Equal("lan", body.GetProperty("site").GetString());
        Assert.Equal(row.Number, body.GetProperty("quoteNumber").GetString());
        Assert.Equal("Reviewed", body.GetProperty("status").GetString());
        Assert.Equal("drops-only", body.GetProperty("kind").GetString());
        var customer = body.GetProperty("customer");
        Assert.Equal(row.Name, customer.GetProperty("name").GetString());
        Assert.Equal(row.Email, customer.GetProperty("email").GetString());
        Assert.Equal("(555) 123-4567", customer.GetProperty("phone").GetString());
        Assert.Equal(20m, Number(body, "subtotal"));
        Assert.Equal(10m, Number(body, "discountPercent"));
        Assert.Equal(18m, Number(body, "total"));
        Assert.Equal(20m, Number(body, "deposit"));
        Assert.True(body.GetProperty("priced").GetBoolean());
        Assert.True(body.GetProperty("editable").GetBoolean());
        Assert.Equal(Base, body.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(Base, body.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(["Line 0", "Line 1"], body.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("description").GetString()));
        var line = body.GetProperty("lines")[0];
        Assert.Equal(1m, Number(line, "quantity"));
        Assert.Equal(10m, Number(line, "unitPrice"));
        Assert.Equal(10m, Number(line, "lineTotal"));
        Assert.False(line.GetProperty("isLabor").GetBoolean());
        Assert.Equal(
            QuoteWorkflow.AllowedFrom(QuoteStatus.Reviewed).Select(x => x.ToString()),
            body.GetProperty("allowedStatuses").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    private static string DetailsWithPhone(string? phone) =>
        new JsonObject
        {
            ["customer"] = new JsonObject { ["name"] = "typed", ["phone"] = phone },
            ["address"] = new JsonObject { ["street"] = "12 Main St", ["city"] = "Springfield", ["state"] = "IL", ["zip"] = "62704" },
            ["centralization"] = "media-panel",
        }.ToJsonString();

    [DbFact]
    public async Task A_customer_with_no_phone_shows_the_phone_given_with_this_quote_and_the_customer_row_is_not_changed()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), customerPhone: null, details: DetailsWithPhone("(555) 987-6543"));

        using var response = await session.Get(Path("lan", row.Number));

        Assert.Equal("(555) 987-6543", (await Body(response)).GetProperty("customer").GetProperty("phone").GetString());
        await using var db = database.Lan();
        Assert.Null((await db.Customers.AsNoTracking().SingleAsync(c => c.Id == row.CustomerId)).Phone);
    }

    [DbFact]
    public async Task The_customers_own_phone_wins_over_the_one_stored_with_the_quote()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), customerPhone: "(555) 123-4567", details: DetailsWithPhone("(555) 987-6543"));

        using var response = await session.Get(Path("lan", row.Number));

        Assert.Equal("(555) 123-4567", (await Body(response)).GetProperty("customer").GetProperty("phone").GetString());
    }

    [DbTheory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task No_phone_anywhere_is_null_and_not_blank(string? stored)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), customerPhone: "  ", details: DetailsWithPhone(stored));

        using var response = await session.Get(Path("lan", row.Number));

        Assert.Equal(JsonValueKind.Null, (await Body(response)).GetProperty("customer").GetProperty("phone").ValueKind);
    }

    [DbFact]
    public async Task A_stored_phone_of_the_wrong_type_shows_no_phone_instead_of_failing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), customerPhone: null, details: """{"customer":{"name":"x","phone":42}}""");

        using var response = await session.Get(Path("lan", row.Number));

        Assert.Equal(JsonValueKind.Null, (await Body(response)).GetProperty("customer").GetProperty("phone").ValueKind);
    }

    [DbFact]
    public async Task The_detail_shows_what_the_customer_sent_with_labels_and_never_their_address_or_browser()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await session.Get(Path("lan", row.Number));

        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("203.0.113.9", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-agent", text, StringComparison.Ordinal);
        Assert.DoesNotContain("sourceIp", text, StringComparison.OrdinalIgnoreCase);
        var request = JsonDocument.Parse(text).RootElement.GetProperty("request");
        Assert.Equal("12 Main St", request.GetProperty("address").GetProperty("street").GetString());
        Assert.Equal("62704", request.GetProperty("address").GetProperty("zip").GetString());
        var home = request.GetProperty("homeInfo");
        Assert.Equal(2, home.GetProperty("stories").GetInt32());
        Assert.True(home.GetProperty("hasCrawlspaceOrBasement").GetBoolean());
        Assert.Equal("1980-2000", home.GetProperty("homeAge").GetString());
        Assert.Equal("Media Panel", request.GetProperty("centralization").GetString());
    }

    [DbFact]
    public async Task A_whole_home_quote_shows_its_answers_and_is_not_priced()
    {
        var (session, _) = await SignedIn();
        const string details = """{"homeInfo":{"stories":1},"wholeHome":{"scope":{"networking":true,"security":false,"voip":true},"internetSpeed":"1 Gbps","hasOwnEquipment":false,"notes":"Please call first","networkingBrand":"someone-new"}}""";
        var row = await Seed(Site.Lan, Token(), kind: QuoteKinds.WholeHome, deposit: 200m, details: details);

        using var response = await session.Get(Path("lan", row.Number));

        var body = await Body(response);
        Assert.False(body.GetProperty("priced").GetBoolean());
        Assert.Empty(body.GetProperty("lines").EnumerateArray());
        Assert.Equal(200m, Number(body, "deposit"));
        var whole = body.GetProperty("request").GetProperty("wholeHome");
        Assert.True(whole.GetProperty("scope").GetProperty("networking").GetBoolean());
        Assert.False(whole.GetProperty("scope").GetProperty("security").GetBoolean());
        Assert.Equal("1 Gbps", whole.GetProperty("internetSpeed").GetString());
        Assert.Equal("Please call first", whole.GetProperty("notes").GetString());
        // A value the contract does not list is shown as it was stored.
        Assert.Equal("someone-new", whole.GetProperty("networkingBrand").GetString());
    }

    [DbFact]
    public async Task Stored_details_that_are_not_the_expected_json_show_nothing_instead_of_failing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), details: """{"address":"oops"}""");

        using var response = await session.Get(Path("lan", row.Number));

        var request = (await Body(response)).GetProperty("request");
        Assert.Equal(JsonValueKind.Null, request.GetProperty("address").ValueKind);
    }

    [DbFact]
    public async Task The_detail_lists_the_quotes_appointments_newest_first()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Approved);
        Guid older, newer;
        await using (var db = database.Lan())
        {
            var first = AppointmentFor(row, Base.AddDays(10), AppointmentStatus.Cancelled);
            var second = AppointmentFor(row, Base.AddDays(20), AppointmentStatus.Scheduled);
            db.Appointments.AddRange(first, second);
            await db.SaveChangesAsync();
            (older, newer) = (first.Id, second.Id);
        }

        using var response = await session.Get(Path("lan", row.Number));

        var appointments = (await Body(response)).GetProperty("appointments").EnumerateArray().ToList();
        Assert.Equal([newer.ToString(), older.ToString()], appointments.Select(a => a.GetProperty("id").GetString()));
        Assert.Equal(["Scheduled", "Cancelled"], appointments.Select(a => a.GetProperty("status").GetString()));
        Assert.Equal(Base.AddDays(20), appointments[0].GetProperty("startsAt").GetDateTimeOffset());
    }

    private static Appointment AppointmentFor(Seeded quote, DateTimeOffset start, AppointmentStatus status) => new()
    {
        CustomerId = quote.CustomerId,
        QuoteId = quote.Id,
        Kind = "survey",
        StartsAt = start,
        EndsAt = start.AddHours(2),
        Status = status,
    };

    [DbFact]
    public async Task An_approved_quote_is_not_editable_and_a_completed_one_has_no_moves()
    {
        var (session, _) = await SignedIn();
        var approved = await Seed(Site.Lan, Token(), QuoteStatus.Approved);
        var completed = await Seed(Site.Lan, Token(), QuoteStatus.Completed);

        var approvedBody = await Body(await session.Get(Path("lan", approved.Number)));
        var completedBody = await Body(await session.Get(Path("lan", completed.Number)));

        Assert.False(approvedBody.GetProperty("editable").GetBoolean());
        Assert.False(completedBody.GetProperty("editable").GetBoolean());
        Assert.Empty(completedBody.GetProperty("allowedStatuses").EnumerateArray());
    }

    [DbFact]
    public async Task A_car_detail_comes_from_the_car_schema()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, $"{Token()} Carl", lines: 1);

        using var response = await session.Get(Path("car", row.Number));

        var body = await Body(response);
        Assert.Equal("car", body.GetProperty("site").GetString());
        Assert.Equal(row.Name, body.GetProperty("customer").GetProperty("name").GetString());
    }

    private const string CarDetails = """{"customer":{"name":"typed","phone":"(555) 999-0000"},"vehicle":{"year":2019,"make":"Ford","model":"F-150","trim":"XLT"},"services":["car-audio","lighting","gone"],"equipment":"we-supply","description":"Head unit and a camera","sourceIp":"203.0.113.9","userAgent":"secret-agent"}""";

    [DbFact]
    public async Task A_car_quote_request_shows_the_vehicle_services_equipment_and_description_and_is_not_priced()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, Token(), kind: QuoteKinds.CarInstall, details: CarDetails, customerPhone: null);

        using var response = await session.Get(Path("car", row.Number));

        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("203.0.113.9", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-agent", text, StringComparison.Ordinal);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("car", body.GetProperty("site").GetString());
        Assert.Equal("car-install", body.GetProperty("kind").GetString());
        Assert.Equal("Car install", body.GetProperty("kindLabel").GetString());
        Assert.False(body.GetProperty("priced").GetBoolean());
        Assert.Equal(0m, Number(body, "total"));
        Assert.Equal(0m, Number(body, "deposit"));
        Assert.Empty(body.GetProperty("lines").EnumerateArray());
        Assert.True(body.GetProperty("editable").GetBoolean());
        Assert.False(body.GetProperty("canInvoice").GetBoolean());

        // The customer row has no phone: the one typed with this quote is shown.
        Assert.Equal("(555) 999-0000", body.GetProperty("customer").GetProperty("phone").GetString());

        var request = body.GetProperty("request");
        var car = request.GetProperty("car");
        Assert.Equal(2019, car.GetProperty("vehicle").GetProperty("year").GetInt32());
        Assert.Equal("Ford", car.GetProperty("vehicle").GetProperty("make").GetString());
        Assert.Equal("F-150", car.GetProperty("vehicle").GetProperty("model").GetString());
        Assert.Equal("XLT", car.GetProperty("vehicle").GetProperty("trim").GetString());
        Assert.Equal(["Car audio", "Lighting and accessories", "gone"], car.GetProperty("services").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("We supply the parts", car.GetProperty("equipment").GetString());
        Assert.Equal("Head unit and a camera", car.GetProperty("description").GetString());

        // The lan-only parts are null, as the page's parser reads them.
        Assert.Equal(JsonValueKind.Null, request.GetProperty("address").ValueKind);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("homeInfo").ValueKind);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("centralization").ValueKind);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("wholeHome").ValueKind);
    }

    [DbFact]
    public async Task A_lan_quote_has_no_car_part_and_a_car_quote_is_read_by_its_site_not_by_its_shape()
    {
        var (session, _) = await SignedIn();
        var lan = await Seed(Site.Lan, Token(), details: CarDetails);
        var car = await Seed(Site.Car, Token());

        var lanBody = await Body(await session.Get(Path("lan", lan.Number)));
        var carBody = await Body(await session.Get(Path("car", car.Number)));

        Assert.Equal(JsonValueKind.Null, lanBody.GetProperty("request").GetProperty("car").ValueKind);
        Assert.Equal(JsonValueKind.Null, carBody.GetProperty("request").GetProperty("homeInfo").ValueKind);
        Assert.Equal(JsonValueKind.Null, carBody.GetProperty("request").GetProperty("car").GetProperty("vehicle").ValueKind);
    }

    [DbFact]
    public async Task A_quote_made_by_the_public_car_form_is_read_back_whole_and_priced_by_the_builder_with_no_deposit()
    {
        var (session, _) = await SignedIn();
        var email = Forms.NewEmail();
        using var created = await host.Forms.Post("/api/car/quotes", CarForms.Quote(email));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var number = (await AdminSession.Json(created)).GetProperty("quoteNumber").GetString()!;

        var detail = await Body(await session.Get(Path("car", number)));
        Assert.Equal("(555) 123-4567", detail.GetProperty("customer").GetProperty("phone").GetString());
        Assert.Equal("Head unit and a backup camera", detail.GetProperty("request").GetProperty("car").GetProperty("description").GetString());
        Assert.False(detail.GetProperty("priced").GetBoolean());
        var version = detail.GetProperty("updatedAt").GetDateTimeOffset();

        var builder = await Body(await session.Get("/api/admin/car/quotes/builder"));
        Assert.Equal(50m, builder.GetProperty("laborRate").GetDecimal());

        // 2 hours of labor at car's rate of 50, and no deposit item anywhere in car's catalog.
        var item = await NewItem(Site.Car, 25m);
        JsonNode[] Lines() => [Labor("Install the head unit", 2m), Cat(item, 3m)];
        var calculated = await Body(await Calculate(session, "car", number, Priced(0, Lines())));
        Assert.Equal(175m, Number(calculated, "total"));
        Assert.Equal(0m, Number(calculated, "deposit"));
        Assert.True(calculated.GetProperty("priced").GetBoolean());

        var saved = await Body(await Put(session, "car", number, Save("Pending", 0m, version, Lines())));
        Assert.True(saved.GetProperty("priced").GetBoolean());
        Assert.Equal(175m, Number(saved, "total"));
        Assert.Equal(0m, Number(saved, "deposit"));
        Assert.Equal(2, saved.GetProperty("lines").GetArrayLength());
        Assert.Equal("Head unit and a backup camera", saved.GetProperty("request").GetProperty("car").GetProperty("description").GetString());
        await using var car = database.Car();
        Assert.Equal((175m, 175m, 0m), await car.Quotes.Where(q => q.QuoteNumber == number).Select(q => new ValueTuple<decimal, decimal, decimal>(q.Subtotal, q.Total, q.Deposit)).SingleAsync());
        Assert.Equal(0, await car.CatalogItems.CountAsync(i => i.Code.StartsWith("DEPOSIT")));
    }

    [DbFact]
    public async Task A_car_quote_with_no_lines_calculates_to_zero_with_no_deposit_and_no_503()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, Token(), kind: QuoteKinds.CarInstall);

        var body = await Body(await Calculate(session, "car", row.Number, Priced(0)));

        Assert.Equal(0m, Number(body, "total"));
        Assert.Equal(0m, Number(body, "deposit"));
        Assert.False(body.GetProperty("priced").GetBoolean());
    }

    [DbFact]
    public async Task A_number_that_exists_only_on_the_other_site_is_a_404_for_every_endpoint()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);

        using var get = await session.Get(Path("car", row.Number));
        using var patch = await Patch(session, "car", row.Number, Move("Pending", "Reviewed"));
        using var put = await Put(session, "car", row.Number, Save("Pending", 0));
        using var calculate = await Calculate(session, "car", row.Number, Priced(0));

        foreach (var response in new[] { get, patch, put, calculate })
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        }

        Assert.Equal((QuoteStatus.Pending, Base), await StoredQuote(Site.Lan, row.Id));
    }

    [DbTheory]
    [InlineData("main", "12345678")]
    [InlineData("dev", "12345678")]
    [InlineData("LAN", "12345678")]
    [InlineData("lan", "1234567")]
    [InlineData("lan", "123456789")]
    [InlineData("lan", "1234567a")]
    [InlineData("lan", "xyz")]
    [InlineData("lan", "%2512345%25")]
    [InlineData("lan", "99999999")]
    public async Task An_unknown_site_a_malformed_number_or_a_missing_quote_is_a_404_without_a_write(string site, string number)
    {
        var (session, _) = await SignedIn();

        using var get = await session.Get(Path(site, number));
        using var patch = await Patch(session, site, number, Move("Pending", "Reviewed"));
        using var put = await Put(session, site, number, Save("Pending", 0));
        using var calculate = await Calculate(session, site, number, Priced(0));

        foreach (var response in new[] { get, patch, put, calculate })
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        }
    }

    // ---- the builder's list ----

    [DbFact]
    public async Task The_builder_route_is_the_builder_and_not_a_quote_number()
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get(Path("lan", "builder"));

        var body = await Body(response);
        Assert.Equal(50m, Number(body, "laborRate"));
        Assert.True(body.GetProperty("items").GetArrayLength() > 0);
    }

    [DbFact]
    public async Task The_builder_offers_only_active_items_that_are_not_a_threshold_or_a_deposit_in_catalog_order()
    {
        var (session, _) = await SignedIn();
        var inactive = await NewItem(Site.Lan, 5m, active: false);
        var threshold = await NewItem(Site.Lan, 5m, unit: CatalogUnitType.Threshold);
        var deposit = await NewItem(Site.Lan, 5m, unit: CatalogUnitType.FlatFee, code: $"DEPOSIT-{Guid.NewGuid():N}"[..20].ToUpperInvariant());
        var usable = await NewItem(Site.Lan, 7.5m);

        using var response = await session.Get(Path("lan", "builder"));

        var body = await Body(response);
        var items = body.GetProperty("items").EnumerateArray().ToList();
        var ids = items.Select(item => Guid.Parse(item.GetProperty("id").GetString()!)).ToList();
        Assert.Contains(usable, ids);
        Assert.DoesNotContain(inactive, ids);
        Assert.DoesNotContain(threshold, ids);
        Assert.DoesNotContain(deposit, ids);
        Assert.DoesNotContain(items, item => item.GetProperty("code").GetString()!.StartsWith("DEPOSIT-", StringComparison.Ordinal));
        var camera = items.Single(item => item.GetProperty("code").GetString() == "CAMERA-INSTALL");
        Assert.Equal(150m, Number(camera, "price"));
        Assert.Equal("Services", camera.GetProperty("category").GetString());
        Assert.False(string.IsNullOrEmpty(camera.GetProperty("unitLabel").GetString()));

        // Only the media panel may be marked as one the customer already has.
        Assert.False(camera.GetProperty("canBeExistingPanel").GetBoolean());
        Assert.Equal(
            ["INSTALL-MPANEL"],
            items.Where(item => item.GetProperty("canBeExistingPanel").GetBoolean()).Select(item => item.GetProperty("code").GetString()));
        await using var db = database.Lan();
        var catalog = await db.CatalogItems.AsNoTracking().ToListAsync();
        var expected = catalog
            .Where(i => i.IsActive && i.UnitType != CatalogUnitType.Threshold && !i.Code.StartsWith("DEPOSIT-", StringComparison.Ordinal))
            .Select(i => i.Id)
            .Order()
            .ToList();
        Assert.Equal(expected, ids.Order().ToList());

        // In the catalog's own order.
        var positions = ids.Select(id => catalog.Single(i => i.Id == id).SortOrder).ToList();
        Assert.Equal(positions.Order().ToList(), positions);
    }

    [DbFact]
    public async Task The_builder_of_the_car_site_reads_the_car_catalog()
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get(Path("car", "builder"));

        var body = await Body(response);
        Assert.DoesNotContain(body.GetProperty("items").EnumerateArray(), item => item.GetProperty("code").GetString() == "CAMERA-INSTALL");
    }

    [DbTheory]
    [InlineData("main")]
    [InlineData("LAN")]
    [InlineData("dev")]
    public async Task The_builder_of_an_unknown_site_is_a_404(string site)
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get(Path(site, "builder"));

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }

    // ---- the status moves ----

    [DbFact]
    public async Task A_move_changes_the_status_sets_updated_at_audits_it_and_answers_with_the_new_detail()
    {
        var (session, email) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);

        using var response = await Patch(session, "lan", row.Number, Move("Pending", "Reviewed"));

        var body = await Body(response);
        Assert.Equal("Reviewed", body.GetProperty("status").GetString());
        Assert.Equal(
            QuoteWorkflow.AllowedFrom(QuoteStatus.Reviewed).Select(x => x.ToString()),
            body.GetProperty("allowedStatuses").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(host.Time.GetUtcNow(), body.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.True(body.GetProperty("editable").GetBoolean());

        Assert.Equal((QuoteStatus.Reviewed, host.Time.GetUtcNow()), await StoredQuote(Site.Lan, row.Id));
        Assert.Single(await StoredLines(Site.Lan, row.Id));

        var audit = Assert.Single(await AuditFor(row.Number));
        Assert.Equal(AuditActions.QuoteUpdate, audit.Action);
        Assert.Equal(Site.Lan, audit.Site);
        Assert.Equal("quote", audit.EntityType);
        Assert.Equal(email, audit.Actor);
        Assert.Equal(session.Client, audit.Ip);
        Assert.Equal(host.Time.GetUtcNow(), audit.At);
        var data = JsonDocument.Parse(audit.Data).RootElement;
        Assert.Equal("Pending", data.GetProperty("from").GetString());
        Assert.Equal("Reviewed", data.GetProperty("to").GetString());
    }

    [DbFact]
    public async Task Approving_a_quote_makes_it_not_editable()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Reviewed);

        using var response = await Patch(session, "lan", row.Number, Move("Reviewed", "Approved"));

        var body = await Body(response);
        Assert.False(body.GetProperty("editable").GetBoolean());
    }

    [DbTheory]
    [InlineData(QuoteStatus.Completed, "Pending")]
    [InlineData(QuoteStatus.Completed, "Rejected")]
    [InlineData(QuoteStatus.Rejected, "Reviewed")]
    [InlineData(QuoteStatus.Rejected, "Completed")]
    [InlineData(QuoteStatus.Approved, "Pending")]
    [InlineData(QuoteStatus.Pending, "Pending")]
    public async Task A_move_the_workflow_does_not_allow_is_a_409_with_a_sentence_and_changes_nothing(QuoteStatus from, string to)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), from);

        using var response = await Patch(session, "lan", row.Number, Move(from.ToString(), to));

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Contains(AdminText_Said(from), problem.GetProperty("detail").GetString());
        Assert.Equal((from, Base), await StoredQuote(Site.Lan, row.Id));
        Assert.Empty(await AuditFor(row.Number));
    }

    private static string AdminText_Said(QuoteStatus status) => char.ToLowerInvariant(status.ToString()[0]) + status.ToString()[1..];

    [DbFact]
    public async Task A_rejected_quote_can_be_reopened_as_pending()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Rejected);

        using var response = await Patch(session, "lan", row.Number, Move("Rejected", "Pending"));

        Assert.Equal("Pending", (await Body(response)).GetProperty("status").GetString());
    }

    [DbTheory]
    [InlineData("pending")]
    [InlineData("New")]
    [InlineData("3")]
    [InlineData("")]
    [InlineData("Reviewed ")]
    public async Task An_unknown_status_is_a_400_naming_it_and_changes_nothing(string status)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await Patch(session, "lan", row.Number, Move("Pending", status));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("status", out _));
        Assert.Equal((QuoteStatus.Pending, Base), await StoredQuote(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task A_patch_without_the_version_or_the_expected_status_is_a_400()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var noVersion = await Patch(session, "lan", row.Number, new JsonObject { ["expectedStatus"] = "Pending", ["status"] = "Reviewed" });
        using var noExpected = await Patch(session, "lan", row.Number, new JsonObject { ["expectedUpdatedAt"] = Base.ToString("O"), ["status"] = "Reviewed" });

        Assert.Equal(HttpStatusCode.BadRequest, noVersion.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noExpected.StatusCode);
        Assert.Equal((QuoteStatus.Pending, Base), await StoredQuote(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task A_quote_moved_since_it_was_opened_is_a_409_to_reload_and_nothing_is_written()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Reviewed);

        using var response = await Patch(session, "lan", row.Number, Move("Pending", "Rejected"));

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Equal("This quote changed since you opened it; reload it.", problem.GetProperty("detail").GetString());
        Assert.Equal((QuoteStatus.Reviewed, Base), await StoredQuote(Site.Lan, row.Id));
        Assert.Empty(await AuditFor(row.Number));
    }

    [DbFact]
    public async Task A_save_made_on_an_older_version_is_a_409_even_at_the_same_status()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var first = await Patch(session, "lan", row.Number, Move("Pending", "Reviewed"));
        var version = (await Body(first)).GetProperty("updatedAt").GetDateTimeOffset();
        using var back = await Patch(session, "lan", row.Number, Move("Reviewed", "Pending", version));
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);

        // Pending again, but the version from before the second move.
        using var stale = await Patch(session, "lan", row.Number, Move("Pending", "Reviewed", version));

        await FormsHost.AssertProblem(stale, HttpStatusCode.Conflict);
        Assert.Equal(QuoteStatus.Pending, (await StoredQuote(Site.Lan, row.Id)).Status);
    }

    [DbFact]
    public async Task Two_admins_moving_one_quote_at_once_get_one_200_and_one_409()
    {
        var (first, _) = await SignedIn();
        var (second, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        var results = await Task.WhenAll(
            Patch(first, "lan", row.Number, Move("Pending", "Reviewed")),
            Patch(second, "lan", row.Number, Move("Pending", "Rejected")));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order().ToList());
        var won = (await AdminSession.Json(results.Single(r => r.StatusCode == HttpStatusCode.OK))).GetProperty("status").GetString();
        Assert.Equal(won, (await StoredQuote(Site.Lan, row.Id)).Status.ToString());
        Assert.Single(await AuditFor(row.Number));
    }

    [DbFact]
    public async Task A_lan_move_never_touches_the_car_quote_with_the_same_number()
    {
        var (session, _) = await SignedIn();
        var name = Token();
        var lan = await Seed(Site.Lan, name, number: "55550002");
        var car = await Seed(Site.Car, name, number: "55550002");

        using var response = await Patch(session, "lan", "55550002", Move("Pending", "Reviewed"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(QuoteStatus.Reviewed, (await StoredQuote(Site.Lan, lan.Id)).Status);
        Assert.Equal((QuoteStatus.Pending, Base), await StoredQuote(Site.Car, car.Id));
        Assert.Equal(Site.Lan, Assert.Single(await AuditFor("55550002")).Site);
    }

    // ---- rejecting a quote with an appointment ----

    [DbTheory]
    [InlineData(AppointmentStatus.Scheduled)]
    [InlineData(AppointmentStatus.Confirmed)]
    [InlineData(AppointmentStatus.InProgress)]
    public async Task A_quote_with_an_active_appointment_cannot_be_rejected_and_nothing_is_written(AppointmentStatus status)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Approved);
        await using (var db = database.Lan())
        {
            db.Appointments.Add(AppointmentFor(row, Base.AddDays(30 + (int)status), status));
            await db.SaveChangesAsync();
        }

        using var response = await Patch(session, "lan", row.Number, Move("Approved", "Rejected"));

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Equal("This quote has a booked appointment. Cancel the appointment first.", problem.GetProperty("detail").GetString());
        Assert.Equal((QuoteStatus.Approved, Base), await StoredQuote(Site.Lan, row.Id));
        Assert.Empty(await AuditFor(row.Number));
    }

    [DbTheory]
    [InlineData(AppointmentStatus.Cancelled)]
    [InlineData(AppointmentStatus.Completed)]
    [InlineData(AppointmentStatus.NoShow)]
    [InlineData(AppointmentStatus.NeedsReview)]
    public async Task A_quote_whose_appointments_are_not_active_can_be_rejected(AppointmentStatus status)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Approved);
        await using (var db = database.Lan())
        {
            db.Appointments.Add(AppointmentFor(row, Base.AddDays(40 + (int)status), status));
            await db.SaveChangesAsync();
        }

        using var response = await Patch(session, "lan", row.Number, Move("Approved", "Rejected"));

        Assert.Equal("Rejected", (await Body(response)).GetProperty("status").GetString());
        Assert.Single(await AuditFor(row.Number));
    }

    [DbFact]
    public async Task A_booking_that_has_the_quote_row_when_the_rejection_comes_makes_the_rejection_wait_and_then_fail()
    {
        var (session, _) = await SignedIn();
        var quote = await Bookings.NewQuote(database);
        var version = (await StoredQuote(Site.Lan, quote.QuoteId)).UpdatedAt;

        // The booking's transaction, held open: it has locked the quote row FOR SHARE and inserted its appointment.
        await using var booking = database.Lan();
        await using var transaction = await booking.Database.BeginTransactionAsync();
        await booking.Database.ExecuteSqlAsync($"SELECT 1 FROM lan.quotes WHERE quote_number = {quote.Number} FOR SHARE");
        booking.Appointments.Add(new Appointment
        {
            CustomerId = quote.CustomerId,
            QuoteId = quote.QuoteId,
            Kind = "survey",
            StartsAt = Base.AddDays(50),
            EndsAt = Base.AddDays(50).AddHours(2),
            Status = AppointmentStatus.Scheduled,
        });
        await booking.SaveChangesAsync();

        var rejection = Patch(session, "lan", quote.Number, Move("Pending", "Rejected", version));
        await Task.Delay(1500);
        Assert.False(rejection.IsCompleted, "the rejection must wait for the booking's lock on the quote");

        await transaction.CommitAsync();
        using var response = await rejection;

        await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Equal((QuoteStatus.Pending, version), await StoredQuote(Site.Lan, quote.QuoteId));
        Assert.Empty(await AuditFor(quote.Number));
    }

    [DbFact]
    public async Task A_rejection_that_has_the_quote_row_when_the_booking_comes_makes_the_booking_wait_and_then_fail()
    {
        var quote = await Bookings.NewQuote(database);
        var version = (await StoredQuote(Site.Lan, quote.QuoteId)).UpdatedAt;
        var date = Bookings.NextDay(database);

        // The rejection's transaction, held open: its conditional update has the quote row.
        await using var rejection = database.Lan();
        await using var transaction = await rejection.Database.BeginTransactionAsync();
        await rejection.Quotes.Where(q => q.Id == quote.QuoteId).ExecuteUpdateAsync(set => set
            .SetProperty(q => q.Status, QuoteStatus.Rejected)
            .SetProperty(q => q.UpdatedAt, version.AddSeconds(1)));

        var booking = host.Forms.Post(Bookings.Path, Bookings.Body(quote, date));
        await Task.Delay(1500);
        Assert.False(booking.IsCompleted, "the booking must wait for the rejection's lock on the quote");

        await transaction.CommitAsync();
        using var response = await booking;

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Equal("This quote can't be booked.", problem.GetProperty("detail").GetString());
        await using var read = database.Lan();
        Assert.False(await read.Appointments.AnyAsync(a => a.QuoteId == quote.QuoteId), "a rejected quote has no appointment");
    }

    [DbFact]
    public async Task A_booking_then_a_rejection_in_turn_leaves_the_quote_pending_and_booked()
    {
        var (session, _) = await SignedIn();
        var quote = await Bookings.NewQuote(database);
        var date = Bookings.NextDay(database);
        using var booked = await host.Forms.Post(Bookings.Path, Bookings.Body(quote, date));
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var version = (await StoredQuote(Site.Lan, quote.QuoteId)).UpdatedAt;

        using var response = await Patch(session, "lan", quote.Number, Move("Pending", "Rejected", version));

        await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Equal(QuoteStatus.Pending, (await StoredQuote(Site.Lan, quote.QuoteId)).Status);
    }

    [DbFact]
    public async Task A_rejection_then_a_booking_in_turn_refuses_the_booking()
    {
        var (session, _) = await SignedIn();
        var quote = await Bookings.NewQuote(database);
        var date = Bookings.NextDay(database);
        var version = (await StoredQuote(Site.Lan, quote.QuoteId)).UpdatedAt;
        using var rejected = await Patch(session, "lan", quote.Number, Move("Pending", "Rejected", version));
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

        using var response = await host.Forms.Post(Bookings.Path, Bookings.Body(quote, date));

        await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        await using var read = database.Lan();
        Assert.False(await read.Appointments.AnyAsync(a => a.QuoteId == quote.QuoteId));
    }

    // ---- the calculation ----

    [DbFact]
    public async Task A_calculation_prices_the_lines_and_writes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var response = await Calculate(session, "lan", row.Number, Priced(10m, Cat(camera, 3m), Labor("Run cable", 2.5m)));

        var body = await Body(response);
        // 3 x 150 = 450 and 2.5 h x 50 = 125: 575 less 10% is 517.50, over the drops threshold, so the 20 deposit.
        Assert.Equal(575m, Number(body, "subtotal"));
        Assert.Equal(10m, Number(body, "discountPercent"));
        Assert.Equal(517.5m, Number(body, "total"));
        Assert.Equal(20m, Number(body, "deposit"));
        Assert.True(body.GetProperty("priced").GetBoolean());
        var lines = body.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(camera.ToString(), lines[0].GetProperty("catalogItemId").GetString());
        Assert.Equal(450m, Number(lines[0], "lineTotal"));
        Assert.Equal(150m, Number(lines[0], "unitPrice"));
        Assert.Equal(JsonValueKind.Null, lines[1].GetProperty("catalogItemId").ValueKind);
        Assert.True(lines[1].GetProperty("isLabor").GetBoolean());
        Assert.Equal(2.5m, Number(lines[1], "laborHours"));
        Assert.Equal(125m, Number(lines[1], "lineTotal"));

        Assert.Equal((QuoteStatus.Pending, Base), await StoredQuote(Site.Lan, row.Id));
        Assert.Equal(["Line 0"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
        Assert.Empty(await AuditFor(row.Number));
    }

    [DbFact]
    public async Task A_calculation_of_no_lines_is_zero_with_the_deposit_of_the_quotes_kind()
    {
        var (session, _) = await SignedIn();
        var drops = await Seed(Site.Lan, Token());
        var whole = await Seed(Site.Lan, Token(), kind: QuoteKinds.WholeHome);

        var dropsBody = await Body(await Calculate(session, "lan", drops.Number, Priced(0)));
        var wholeBody = await Body(await Calculate(session, "lan", whole.Number, Priced(0)));

        Assert.Equal(0m, Number(dropsBody, "total"));
        Assert.Equal(0m, Number(dropsBody, "deposit"));
        Assert.False(dropsBody.GetProperty("priced").GetBoolean());
        Assert.Equal(0m, Number(wholeBody, "total"));
        Assert.Equal(200m, Number(wholeBody, "deposit"));
        Assert.False(wholeBody.GetProperty("priced").GetBoolean());
    }

    [DbFact]
    public async Task A_calculation_does_not_need_the_version()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Approved);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        // It writes nothing, so it also works for a quote whose lines can no longer be saved.
        using var response = await Calculate(session, "lan", row.Number, Priced(0, Cat(camera, 1m)));

        Assert.Equal(150m, Number(await Body(response), "total"));
    }

    [DbFact]
    public async Task The_calculation_and_the_save_give_the_same_amounts()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), kind: QuoteKinds.WholeHome, deposit: 200m);
        var item = await NewItem(Site.Lan, 10.05m);
        var lines = new JsonNode[] { Cat(item, 1m), Labor("Survey", 1.25m) };

        var calculated = await Body(await Calculate(session, "lan", row.Number, Priced(50m, [.. lines.Select(l => l.DeepClone())])));
        var saved = await Body(await Put(session, "lan", row.Number, Save("Pending", 50m, Base, lines)));

        foreach (var name in new[] { "subtotal", "total", "deposit", "discountPercent" })
        {
            Assert.Equal(Number(calculated, name), Number(saved, name));
        }
    }

    // ---- saving lines ----

    [DbFact]
    public async Task A_save_replaces_the_lines_with_the_computed_amounts_moves_the_version_and_audits_it()
    {
        var (session, email) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 2);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var response = await Put(session, "lan", row.Number, Save("Pending", 10m, Base, Cat(camera, 3m), Labor("  Run cable  ", 2.5m)));

        var body = await Body(response);
        Assert.Equal(575m, Number(body, "subtotal"));
        Assert.Equal(10m, Number(body, "discountPercent"));
        Assert.Equal(517.5m, Number(body, "total"));
        Assert.Equal(20m, Number(body, "deposit"));
        Assert.Equal(host.Time.GetUtcNow(), body.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal("Pending", body.GetProperty("status").GetString());
        Assert.Equal(2, body.GetProperty("lines").GetArrayLength());
        Assert.Equal("Run cable", body.GetProperty("lines")[1].GetProperty("description").GetString());

        var stored = await StoredLines(Site.Lan, row.Id);
        Assert.Equal(2, stored.Count);
        Assert.Equal(camera, stored[0].CatalogItemId);
        Assert.Equal((3m, 150m, 450m, false, null), (stored[0].Quantity, stored[0].UnitPrice, stored[0].LineTotal, stored[0].IsLabor, stored[0].LaborHours));
        Assert.Null(stored[1].CatalogItemId);
        Assert.Equal("Run cable", stored[1].Description);
        Assert.Equal((2.5m, 50m, 125m, true, (decimal?)2.5m), (stored[1].Quantity, stored[1].UnitPrice, stored[1].LineTotal, stored[1].IsLabor, stored[1].LaborHours));
        Assert.Equal([0, 1], stored.Select(l => l.SortOrder));
        await using (var db = database.Lan())
        {
            var quote = await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == row.Id);
            Assert.Equal((575m, 10m, 517.5m, 20m), (quote.Subtotal, quote.DiscountPercent, quote.Total, quote.Deposit));
            Assert.Equal(host.Time.GetUtcNow(), quote.UpdatedAt);
        }

        var audit = Assert.Single(await AuditFor(row.Number));
        Assert.Equal(AuditActions.QuotePrice, audit.Action);
        Assert.Equal(Site.Lan, audit.Site);
        Assert.Equal(email, audit.Actor);
        var data = JsonDocument.Parse(audit.Data).RootElement;
        Assert.Equal(2, data.GetProperty("lineCount").GetInt32());
        Assert.Equal(20m, data.GetProperty("fromTotal").GetDecimal());
        Assert.Equal(517.5m, data.GetProperty("toTotal").GetDecimal());
        Assert.Equal(10m, data.GetProperty("discountPercent").GetDecimal());
        Assert.DoesNotContain("Run cable", audit.Data, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task A_whole_home_quote_with_no_lines_becomes_priced_by_a_save()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), kind: QuoteKinds.WholeHome, deposit: 200m);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(camera, 40m)));

        var body = await Body(response);
        Assert.True(body.GetProperty("priced").GetBoolean());
        Assert.Equal(6000m, Number(body, "total"));
        Assert.Equal(200m, Number(body, "deposit"));
    }

    [DbFact]
    public async Task A_save_of_no_lines_clears_them_and_is_a_zero_quote_with_the_deposit_of_its_kind()
    {
        var (session, _) = await SignedIn();
        var drops = await Seed(Site.Lan, Token(), lines: 3);
        var whole = await Seed(Site.Lan, Token(), kind: QuoteKinds.WholeHome, lines: 1);

        var dropsBody = await Body(await Put(session, "lan", drops.Number, Save("Pending", 25m)));
        var wholeBody = await Body(await Put(session, "lan", whole.Number, Save("Pending", 0m)));

        Assert.Equal(0m, Number(dropsBody, "subtotal"));
        Assert.Equal(0m, Number(dropsBody, "total"));
        Assert.Equal(0m, Number(dropsBody, "deposit"));
        Assert.False(dropsBody.GetProperty("priced").GetBoolean());
        Assert.Equal(25m, Number(dropsBody, "discountPercent"));
        Assert.Empty(await StoredLines(Site.Lan, drops.Id));
        Assert.Equal(200m, Number(wholeBody, "deposit"));
        Assert.Empty(await StoredLines(Site.Lan, whole.Id));
    }

    [DbTheory]
    [InlineData(QuoteStatus.Pending, true)]
    [InlineData(QuoteStatus.Reviewed, true)]
    [InlineData(QuoteStatus.Approved, false)]
    [InlineData(QuoteStatus.Rejected, false)]
    [InlineData(QuoteStatus.Completed, false)]
    public async Task Lines_can_be_saved_only_while_pending_or_reviewed(QuoteStatus status, bool allowed)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), status, lines: 1);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var response = await Put(session, "lan", row.Number, Save(status.ToString(), 0m, Base, Cat(camera, 1m)));

        if (allowed)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal([camera], (await StoredLines(Site.Lan, row.Id)).Select(l => l.CatalogItemId));
        }
        else
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
            Assert.Equal(["Line 0"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
            Assert.Equal((status, Base), await StoredQuote(Site.Lan, row.Id));
            Assert.Empty(await AuditFor(row.Number));
        }
    }

    [DbFact]
    public async Task A_save_on_a_stale_version_or_status_is_a_409_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), QuoteStatus.Reviewed, lines: 1);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var staleStatus = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(camera, 1m)));
        using var staleVersion = await Put(session, "lan", row.Number, Save("Reviewed", 0m, Base.AddSeconds(-1), Cat(camera, 1m)));

        foreach (var response in new[] { staleStatus, staleVersion })
        {
            var problem = await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
            Assert.Equal("This quote changed since you opened it; reload it.", problem.GetProperty("detail").GetString());
        }

        Assert.Equal(["Line 0"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
        Assert.Equal((QuoteStatus.Reviewed, Base), await StoredQuote(Site.Lan, row.Id));
        Assert.Empty(await AuditFor(row.Number));
    }

    [DbFact]
    public async Task Two_saves_from_one_version_get_one_200_and_one_409_and_the_lines_are_exactly_the_winners()
    {
        var (first, _) = await SignedIn();
        var (second, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 4);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");
        var doorbell = await CatalogId(Site.Lan, "DOORBELL-INSTALL");

        var results = await Task.WhenAll(
            Put(first, "lan", row.Number, Save("Pending", 0m, Base, Cat(camera, 1m), Cat(camera, 2m))),
            Put(second, "lan", row.Number, Save("Pending", 0m, Base, Cat(doorbell, 5m), Labor("Wiring", 1m), Cat(doorbell, 1m))));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order().ToList());
        var winner = await AdminSession.Json(results.Single(r => r.StatusCode == HttpStatusCode.OK));
        var stored = await StoredLines(Site.Lan, row.Id);
        Assert.Equal(
            winner.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("id").GetString()),
            stored.Select(l => l.Id.ToString()));
        Assert.Equal(Number(winner, "subtotal"), stored.Sum(l => l.LineTotal));
        Assert.Single(await AuditFor(row.Number));
        Assert.DoesNotContain(stored, l => l.Description.StartsWith("Line ", StringComparison.Ordinal));
    }

    [DbFact]
    public async Task A_save_and_a_move_from_one_version_take_turns()
    {
        var (first, _) = await SignedIn();
        var (second, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        var results = await Task.WhenAll(
            Put(first, "lan", row.Number, Save("Pending", 0m, Base, Cat(camera, 1m))),
            Patch(second, "lan", row.Number, Move("Pending", "Approved")));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order().ToList());
        Assert.Single(await AuditFor(row.Number));
    }

    [DbFact]
    public async Task A_save_that_is_refused_leaves_the_old_lines_and_amounts_untouched()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 2);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        // The second line is wrong: the first, valid one must not be saved without it.
        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(camera, 1m), Cat(camera, 0m)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines[1].quantity", out _));
        Assert.Equal(["Line 0", "Line 1"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
        await using var db = database.Lan();
        var quote = await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == row.Id);
        Assert.Equal((20m, Base), (quote.Total, quote.UpdatedAt));
        Assert.Empty(await AuditFor(row.Number));
    }

    // ---- amounts ----

    [DbTheory]
    [InlineData("0.01", "1.50")]
    [InlineData("9999.99", "1499998.50")]
    [InlineData("2.5", "375.00")]
    public async Task Quantities_from_a_cent_to_9999_99_are_priced_exactly(string quantity, string total)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(camera, Decimal(quantity))));

        Assert.Equal(Decimal(total), Number(await Body(response), "total"));
    }

    private static decimal Decimal(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    [DbTheory]
    [InlineData("10000")]
    [InlineData("1.234")]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task A_quantity_out_of_range_or_with_too_many_decimals_is_a_400_on_that_line(string quantity)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(camera, 1m), Cat(camera, Decimal(quantity))));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines[1].quantity", out _));
        Assert.Equal(["Line 0"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
    }

    [DbTheory]
    [InlineData("0", "100")]
    [InlineData("100", "0")]
    [InlineData("12.5", "87.5")]
    [InlineData("33.33", "66.67")]
    public async Task The_discount_bounds_and_fractions_are_applied(string discount, string total)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var item = await NewItem(Site.Lan, 100m);

        using var response = await Put(session, "lan", row.Number, Save("Pending", Decimal(discount), Base, Cat(item, 1m)));

        var body = await Body(response);
        Assert.Equal(Decimal(total), Number(body, "total"));
        Assert.Equal(100m, Number(body, "subtotal"));
    }

    [DbTheory]
    [InlineData("100.01")]
    [InlineData("-0.01")]
    [InlineData("12.345")]
    public async Task A_discount_out_of_range_or_with_three_decimals_is_a_400_and_never_rounded(string discount)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);

        using var response = await Put(session, "lan", row.Number, Save("Pending", Decimal(discount), Base));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("discountPercent", out _));
        Assert.Single(await StoredLines(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task A_missing_discount_is_a_400_so_a_save_cannot_reset_it_by_accident()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var body = Save("Pending", 0m, Base);
        body.Remove("discountPercent");

        using var response = await Put(session, "lan", row.Number, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [DbFact]
    public async Task A_midpoint_rounds_away_from_zero_for_a_line_and_for_the_discounted_total()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var cheap = await NewItem(Site.Lan, 0.05m);
        var odd = await NewItem(Site.Lan, 10.05m);

        // 0.5 x 0.05 = 0.025 is 0.03; 10.05 at 50% is 5.025, which is 5.03.
        var line = await Body(await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(cheap, 0.5m))));
        var discounted = await Body(await Put(session, "lan", row.Number, Save("Pending", 50m, line.GetProperty("updatedAt").GetDateTimeOffset(), Cat(odd, 1m))));

        Assert.Equal(0.03m, Number(line.GetProperty("lines")[0], "lineTotal"));
        Assert.Equal(0.03m, Number(line, "total"));
        Assert.Equal(10.05m, Number(discounted, "subtotal"));
        Assert.Equal(5.03m, Number(discounted, "total"));
    }

    [DbTheory]
    [InlineData("100.00", 0)]
    [InlineData("100.01", 20)]
    [InlineData("99.99", 0)]
    public async Task A_drops_deposit_is_owed_only_over_the_threshold(string price, int deposit)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var item = await NewItem(Site.Lan, Decimal(price));

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(item, 1m)));

        Assert.Equal(deposit, Number(await Body(response), "deposit"));
    }

    [DbFact]
    public async Task A_line_too_large_for_the_column_is_a_400_and_never_a_server_error()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);
        var huge = await NewItem(Site.Lan, 9_999_999_999.99m);

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Cat(huge, 2m)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines", out _));
        Assert.Equal(["Line 0"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
    }

    // ---- which lines are allowed ----

    [DbFact]
    public async Task An_inactive_a_threshold_a_deposit_an_unknown_and_another_sites_item_are_each_a_400_on_their_line()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");
        var inactive = await NewItem(Site.Lan, 5m, active: false);
        var threshold = await CatalogId(Site.Lan, "DEPOSIT-DROPS");
        var deposit = await CatalogId(Site.Lan, "DEPOSIT-WHOLE");
        var fromCar = await NewItem(Site.Car, 5m);

        using var response = await Put(
            session,
            "lan",
            row.Number,
            Save("Pending", 0m, Base, Cat(camera, 1m), Cat(inactive, 1m), Cat(threshold, 1m), Cat(deposit, 1m), Cat(Guid.NewGuid(), 1m), Cat(fromCar, 1m)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await AdminSession.Json(response)).GetProperty("errors");
        var keys = errors.EnumerateObject().Select(p => p.Name).Order().ToList();
        Assert.Equal(
            ["lines[1].catalogItemId", "lines[2].catalogItemId", "lines[3].catalogItemId", "lines[4].catalogItemId", "lines[5].catalogItemId"],
            keys);
        Assert.Equal(["Line 0"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
    }

    [DbFact]
    public async Task A_hundred_lines_are_saved_and_a_hundred_and_one_are_a_400()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");
        JsonNode[] Many(int count) => [.. Enumerable.Range(0, count).Select(_ => (JsonNode)Cat(camera, 1m))];

        using var tooMany = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Many(101)));
        using var ok = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Many(100)));

        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.True((await AdminSession.Json(tooMany)).GetProperty("errors").TryGetProperty("lines", out _));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(100, (await StoredLines(Site.Lan, row.Id)).Count);
    }

    [DbFact]
    public async Task A_labor_description_of_200_characters_is_saved_and_201_or_blank_is_a_400()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var tooLong = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Labor(new string('a', 201), 1m)));
        using var blank = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Labor("   ", 1m)));
        using var ok = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Labor(new string('a', 200), 1m)));

        foreach (var response in new[] { tooLong, blank })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines[0].labor.description", out _));
        }

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [DbFact]
    public async Task A_line_that_is_neither_a_catalog_item_nor_labor_is_a_400()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, new JsonObject()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines[0]", out _));
    }

    [DbFact]
    public async Task A_quantity_of_the_wrong_type_is_a_400_naming_its_path()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");
        var body = Save("Pending", 0m, Base, new JsonObject { ["catalogItemId"] = camera.ToString(), ["quantity"] = "two" });

        using var response = await Put(session, "lan", row.Number, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines[0].quantity", out _));
    }

    [DbFact]
    public async Task The_car_site_prices_nothing_without_its_own_catalog_and_deposit_items_and_says_so()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, Token());

        using var response = await Calculate(session, "car", row.Number, Priced(0));

        // The car site has no price list yet (unit 20): no zero deposit is guessed.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [DbFact]
    public async Task A_quote_of_a_kind_the_calculator_does_not_know_cannot_be_priced_by_hand()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), kind: "something-else");

        using var response = await Calculate(session, "lan", row.Number, Priced(0));

        await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
    }

    // ---- the size of the body ----

    // 100 labor lines of 200 wide characters: about 130 KB once the client escapes them (\uXXXX), well over the 32 KB the
    // public forms allow, and every line is within the documented limits.
    private static JsonNode[] WideLaborLines() =>
        [.. Enumerable.Range(0, QuoteLinesValidator.MaxLines).Select(_ => (JsonNode)Labor(new string('\u3042', QuoteLinesValidator.MaxDescriptionLength), 1m))];

    [DbFact]
    public async Task The_largest_valid_set_of_lines_is_calculated_and_saved()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        Assert.True(Priced(0, WideLaborLines()).ToJsonString().Length > 32 * 1024);

        using var calculated = await Calculate(session, "lan", row.Number, Priced(0, WideLaborLines()));
        using var saved = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, WideLaborLines()));

        Assert.Equal(5000m, Number(await Body(calculated), "total"));
        Assert.Equal(5000m, Number(await Body(saved), "total"));
        Assert.Equal(100, (await StoredLines(Site.Lan, row.Id)).Count);
    }

    [DbFact]
    public async Task A_body_over_the_quote_limit_is_a_413_for_the_calculation_and_the_save_and_writes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);
        var body = Save("Pending", 0m, Base);
        body["padding"] = new string('a', 256 * 1024);

        using var calculated = await Calculate(session, "lan", row.Number, body.DeepClone());
        using var saved = await Put(session, "lan", row.Number, body);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, calculated.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, saved.StatusCode);
        Assert.Equal(["Line 0"], (await StoredLines(Site.Lan, row.Id)).Select(l => l.Description));
    }

    // ---- a media panel the customer already has ----

    private static JsonObject ExistingPanel(Guid id, decimal quantity = 1m)
    {
        var line = Cat(id, quantity);
        line["existingPanel"] = true;
        return line;
    }

    [DbFact]
    public async Task An_existing_panel_line_is_priced_at_no_charge_by_the_calculation_and_the_save()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var panel = await CatalogId(Site.Lan, "INSTALL-MPANEL");
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        var calculated = await Body(await Calculate(session, "lan", row.Number, Priced(0, ExistingPanel(panel), Cat(camera, 1m))));
        var saved = await Body(await Put(session, "lan", row.Number, Save("Pending", 0m, Base, ExistingPanel(panel), Cat(camera, 1m))));

        foreach (var body in new[] { calculated, saved })
        {
            Assert.Equal(150m, Number(body, "subtotal"));
            Assert.Equal(150m, Number(body, "total"));
            Assert.Equal(0m, Number(body.GetProperty("lines")[0], "unitPrice"));
            Assert.Equal(0m, Number(body.GetProperty("lines")[0], "lineTotal"));
        }

        var stored = await StoredLines(Site.Lan, row.Id);
        Assert.Equal(panel, stored[0].CatalogItemId);
        Assert.EndsWith("(existing panel)", stored[0].Description, StringComparison.Ordinal);
        Assert.Equal((0m, 0m), (stored[0].UnitPrice, stored[0].LineTotal));
        Assert.Equal(150m, stored[1].UnitPrice);
    }

    [DbFact]
    public async Task A_line_stored_at_no_charge_for_the_media_panel_loads_as_an_existing_panel_and_saves_back_at_no_charge()
    {
        var (session, _) = await SignedIn();
        var panel = await CatalogId(Site.Lan, "INSTALL-MPANEL");
        // What the public form stores for a panel the customer has.
        var row = await Seed(Site.Lan, Token(), extraLine: new QuoteLine
        {
            CatalogItemId = panel,
            Description = "Media panel install (existing panel)",
            Quantity = 1m,
            UnitPrice = 0m,
            LineTotal = 0m,
        });
        var full = await Seed(Site.Lan, Token(), extraLine: new QuoteLine
        {
            CatalogItemId = panel,
            Description = "Media panel install",
            Quantity = 1m,
            UnitPrice = 100m,
            LineTotal = 100m,
        });

        var detail = await Body(await session.Get(Path("lan", row.Number)));
        var fullDetail = await Body(await session.Get(Path("lan", full.Number)));
        var saved = await Body(await Put(session, "lan", row.Number, Save("Pending", 0m, Base, ExistingPanel(panel))));

        Assert.True(detail.GetProperty("lines")[0].GetProperty("existingPanel").GetBoolean());
        Assert.False(fullDetail.GetProperty("lines")[0].GetProperty("existingPanel").GetBoolean());
        Assert.Equal(0m, Number(saved, "total"));
        Assert.True(saved.GetProperty("lines")[0].GetProperty("existingPanel").GetBoolean());
    }

    [DbFact]
    public async Task The_existing_panel_flag_on_another_item_or_on_labor_is_a_400_on_that_line()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");
        var labor = Labor("Survey", 1m);
        labor["existingPanel"] = true;

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, ExistingPanel(camera), labor));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await AdminSession.Json(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("lines[0].existingPanel", out _));
        Assert.True(errors.TryGetProperty("lines[1].existingPanel", out _));
        Assert.Empty(await StoredLines(Site.Lan, row.Id));
    }

    // ---- purchased equipment ----

    [DbFact]
    public async Task A_calculation_prices_equipment_with_its_fee_inside_and_shows_the_cost_and_the_fee()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var camera = await CatalogId(Site.Lan, "CAMERA-INSTALL");

        using var response = await Calculate(
            session,
            "lan",
            row.Number,
            Priced(0m, Cat(camera, 1m), Labor("Survey", 1m), Equipment("Camera kit", 4m, 100m), Equipment("Cheap part", 3m, 33.33m)));

        var body = await Body(response);
        // 150 + 50 + 4 x 110 + 3 x 36.66 = 750 less nothing, and equipment alone is over the drops threshold anyway.
        Assert.Equal(749.98m, Number(body, "subtotal"));
        Assert.Equal(749.98m, Number(body, "total"));
        var lines = body.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(4, lines.Count);
        foreach (var other in lines.Take(2))
        {
            Assert.Equal(JsonValueKind.Null, other.GetProperty("unitCost").ValueKind);
            Assert.Equal(JsonValueKind.Null, other.GetProperty("fee").ValueKind);
        }

        Assert.Equal(JsonValueKind.Null, lines[2].GetProperty("catalogItemId").ValueKind);
        Assert.False(lines[2].GetProperty("isLabor").GetBoolean());
        Assert.Equal((4m, 110m, 440m, 100m, 40m), (Number(lines[2], "quantity"), Number(lines[2], "unitPrice"), Number(lines[2], "lineTotal"), Number(lines[2], "unitCost"), Number(lines[2], "fee")));
        Assert.Equal((3m, 36.66m, 109.98m, 33.33m, 9.99m), (Number(lines[3], "quantity"), Number(lines[3], "unitPrice"), Number(lines[3], "lineTotal"), Number(lines[3], "unitCost"), Number(lines[3], "fee")));
        Assert.Empty(await StoredLines(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task Equipment_alone_can_cross_the_drops_deposit_threshold()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await Calculate(session, "lan", row.Number, Priced(0m, Equipment("Camera kit", 1m, 400m)));

        var body = await Body(response);
        Assert.Equal(440m, Number(body, "total"));
        Assert.Equal(20m, Number(body, "deposit"));
    }

    [DbFact]
    public async Task A_save_stores_the_cost_and_the_detail_reads_it_back_with_the_fee_and_a_resave_keeps_it()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token(), lines: 1);

        using var response = await Put(session, "lan", row.Number, Save("Pending", 10m, Base, Equipment("Camera kit", 1m, 400m), Labor("Install", 2m)));

        var body = await Body(response);
        // 440 + 100 = 540, less 10% is 486.
        Assert.Equal(540m, Number(body, "subtotal"));
        Assert.Equal(486m, Number(body, "total"));
        var stored = await StoredLines(Site.Lan, row.Id);
        Assert.Equal((400m, 440m, 440m, false), (stored[0].UnitCost, stored[0].UnitPrice, stored[0].LineTotal, stored[0].IsLabor));
        Assert.Null(stored[0].CatalogItemId);
        Assert.Null(stored[1].UnitCost);

        var detail = await Body(await session.Get(Path("lan", row.Number)));
        var first = detail.GetProperty("lines")[0];
        Assert.Equal((400m, 40m, 440m), (Number(first, "unitCost"), Number(first, "fee"), Number(first, "unitPrice")));
        Assert.False(first.GetProperty("existingPanel").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("lines")[1].GetProperty("unitCost").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("lines")[1].GetProperty("fee").ValueKind);

        // Edit the quote (a new discount) and save it again with the same equipment: the cost survives.
        var version = detail.GetProperty("updatedAt").GetDateTimeOffset();
        using var again = await Put(session, "lan", row.Number, Save("Pending", 0m, version, Equipment("Camera kit", 1m, 400m)));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal([400m], (await StoredLines(Site.Lan, row.Id)).Select(l => l.UnitCost));
    }

    [DbFact]
    public async Task Replacing_an_equipment_line_by_labor_leaves_no_cost_behind()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var saved = await Body(await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Equipment("Camera kit", 1m, 400m))));
        var version = saved.GetProperty("updatedAt").GetDateTimeOffset();

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, version, Labor("Camera kit", 1m)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = Assert.Single(await StoredLines(Site.Lan, row.Id));
        Assert.True(stored.IsLabor);
        Assert.Null(stored.UnitCost);
    }

    [DbFact]
    public async Task Equipment_over_the_maximum_once_the_fee_is_in_is_a_400_and_never_a_server_error()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var calculated = await Calculate(session, "lan", row.Number, Priced(0m, Equipment("Gold", 1m, 9999999999.99m)));
        using var saved = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, Equipment("Gold", 1m, 9999999999.99m)));

        foreach (var response in new[] { calculated, saved })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines", out _));
        }

        Assert.Empty(await StoredLines(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task Equipment_with_a_bad_quantity_or_cost_is_a_400_on_that_field()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());

        using var response = await Put(
            session,
            "lan",
            row.Number,
            Save("Pending", 0m, Base, Equipment("Kit", 1.5m, 10m), Equipment("Kit", 1m, 0.001m), Equipment(" ", 1m, 10m)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await AdminSession.Json(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("lines[0].equipment.quantity", out _));
        Assert.True(errors.TryGetProperty("lines[1].equipment.unitCost", out _));
        Assert.True(errors.TryGetProperty("lines[2].equipment.description", out _));
        Assert.Empty(await StoredLines(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task A_line_of_two_kinds_is_a_400_naming_the_three()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, Token());
        var both = Equipment("Kit", 1m, 10m);
        both["labor"] = new JsonObject { ["description"] = "x", ["hours"] = 1m };

        using var response = await Put(session, "lan", row.Number, Save("Pending", 0m, Base, both));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await AdminSession.Json(response)).GetProperty("errors");
        Assert.Contains("equipment with a cost", errors.GetProperty("lines[0]")[0].GetString(), StringComparison.Ordinal);
    }

    [DbFact]
    public async Task An_equipment_line_on_a_car_quote_is_a_400_for_the_calculation_and_the_save_and_writes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, Token(), kind: QuoteKinds.CarInstall);

        using var calculated = await Calculate(session, "car", row.Number, Priced(0m, Equipment("Head unit", 1m, 200m)));
        using var saved = await Put(session, "car", row.Number, Save("Pending", 0m, Base, Equipment("Head unit", 1m, 200m)));

        foreach (var response in new[] { calculated, saved })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("lines[0].equipment", out _));
        }

        Assert.Empty(await StoredLines(Site.Car, row.Id));
    }

    [DbFact]
    public async Task The_builder_answers_the_fee_percent_for_lan_and_none_for_car()
    {
        var (session, _) = await SignedIn();

        var lan = await Body(await session.Get("/api/admin/lan/quotes/builder"));
        var car = await Body(await session.Get("/api/admin/car/quotes/builder"));

        Assert.Equal(10m, Number(lan, "equipmentFeePercent"));
        Assert.Equal(JsonValueKind.Null, car.GetProperty("equipmentFeePercent").ValueKind);
    }
}
