using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The car site's vehicle price list, as an admin sees and changes it. On the catalog's collection (one shared admin host); each
// test makes a make and model of its own, so no test reads another's entries, and a test that sets the labor rate puts it back.
[Collection(CatalogCollection.Name)]
public class VehiclePriceAdminTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    private static string PricesPath(string site) => $"/api/admin/{site}/vehicle-prices";

    private static string PricePath(string site, Guid id) => $"{PricesPath(site)}/{id}";

    // A make and model nothing else uses: 14 letters and digits, which key to themselves lower-cased.
    private static string Name(string prefix) => VehiclePriceRows.Name(prefix);

    private static JsonObject Body(
        string make,
        string model,
        int from = 2018,
        int to = 2022,
        string service = "car-audio",
        decimal hours = 0m,
        params (Guid Item, decimal Quantity)[] parts) => new()
        {
            ["make"] = make,
            ["model"] = model,
            ["yearFrom"] = from,
            ["yearTo"] = to,
            ["service"] = service,
            ["laborHours"] = hours,
            ["parts"] = new JsonArray([.. parts.Select(part => (JsonNode)new JsonObject
            {
                ["catalogItemId"] = part.Item.ToString(),
                ["quantity"] = part.Quantity,
            })]),
        };

    private static JsonObject WithVersion(JsonObject body, DateTimeOffset version)
    {
        body["expectedUpdatedAt"] = Version(version);
        return body;
    }

    private static Task<HttpResponseMessage> Post(AdminSession session, string site, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Post, PricesPath(site), body, withToken);

    private static Task<HttpResponseMessage> PutPrice(AdminSession session, string site, Guid id, JsonNode? body) =>
        session.Send(HttpMethod.Put, PricePath(site, id), body, true);

    private static Task<HttpResponseMessage> Active(AdminSession session, string site, Guid id, bool isActive, DateTimeOffset version) =>
        session.Send(
            HttpMethod.Patch,
            $"{PricePath(site, id)}/active",
            new JsonObject { ["isActive"] = isActive, ["expectedUpdatedAt"] = Version(version) },
            true);

    private static Task<HttpResponseMessage> Remove(AdminSession session, string site, Guid id, DateTimeOffset version) =>
        session.Send(HttpMethod.Delete, PricePath(site, id), new JsonObject { ["expectedUpdatedAt"] = Version(version) }, true);

    private async Task<JsonElement> PriceDetail(AdminSession session, Guid id)
    {
        using var response = await session.Get(PricePath("car", id));
        return await Ok(response);
    }

    private async Task<VehiclePrice?> StoredPrice(Guid id)
    {
        await using var db = database.Car();
        return await db.VehiclePrices.AsNoTracking().SingleOrDefaultAsync(price => price.Id == id);
    }

    private async Task<List<(Guid Item, decimal Quantity)>> StoredPriceParts(Guid id)
    {
        await using var db = database.Car();
        var rows = await db.VehiclePriceParts.AsNoTracking().Where(part => part.VehiclePriceId == id).ToListAsync();
        return [.. rows.OrderBy(part => part.CatalogItemId).Select(part => (part.CatalogItemId, part.Quantity))];
    }

    // ---- who may ----

    [DbFact]
    public async Task Signed_out_every_route_is_a_401()
    {
        var session = host.NewSession();
        var id = Guid.NewGuid();

        using var list = await session.Get(PricesPath("car"));
        using var detail = await session.Get(PricePath("car", id));

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, detail.StatusCode);
    }

    [DbFact]
    public async Task A_write_without_the_antiforgery_token_makes_nothing()
    {
        var session = await SignedIn();
        var make = Name("Tok");
        var item = await SeedItem(Site.Car);

        using var response = await Post(session, "car", Body(make, "Civic", parts: (item.Id, 1m)), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = database.Car();
        Assert.False(await db.VehiclePrices.AnyAsync(price => price.Make == make));
    }

    [DbFact]
    public async Task Lan_and_any_other_site_have_no_routes_for_the_list()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var id = Guid.NewGuid();

        foreach (var site in new[] { "lan", "main", "CAR", "x" })
        {
            using var list = await session.Get(PricesPath(site));
            using var detail = await session.Get(PricePath(site, id));
            using var create = await Post(session, site, Body(Name("Lan"), "Civic", parts: (item.Id, 1m)));
            using var replace = await PutPrice(session, site, id, WithVersion(Body("A", "B", parts: (item.Id, 1m)), DateTimeOffset.UtcNow));
            using var active = await Active(session, site, id, false, DateTimeOffset.UtcNow);
            using var remove = await Remove(session, site, id, DateTimeOffset.UtcNow);

            foreach (var response in new[] { list, detail, create, replace, active, remove })
            {
                await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
            }
        }

        await using var lan = database.Lan();
        Assert.False(await lan.VehiclePrices.AnyAsync());
    }

    [DbFact]
    public async Task An_id_that_is_not_a_hyphenated_guid_is_a_404_without_a_read()
    {
        var session = await SignedIn();

        foreach (var id in new[] { "abc", "00000000-0000-0000-0000-000000000000", Guid.NewGuid().ToString("N"), "1" })
        {
            using var response = await session.Get($"{PricesPath("car")}/{id}");
            await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        }
    }

    // ---- the list ----

    [DbFact]
    public async Task The_list_is_sorted_by_make_model_service_and_years_and_says_what_each_entry_is()
    {
        var session = await SignedIn();
        var make = Name("Srt");
        var item = await SeedItem(Site.Car);
        var later = await VehiclePriceRows.PriceAsync(database, make, "Civic", "car-audio", 2020, 2022, 0m, true, false, (await Item(item), 2m));
        var earlier = await VehiclePriceRows.PriceAsync(database, make, "Civic", "car-audio", 2010, 2015, 1.5m);
        var other = await VehiclePriceRows.PriceAsync(database, make, "Accord", "security", 2010, 2015, 1m, false);

        var list = await GetPrices(session, $"?q={make}");

        Assert.False(list.GetProperty("truncated").GetBoolean());
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([other.Id, earlier.Id, later.Id], items.Select(row => row.GetProperty("id").GetGuid()).ToArray());
        var first = items[2];
        Assert.Equal(make, first.GetProperty("make").GetString());
        Assert.Equal(2020, first.GetProperty("yearFrom").GetInt32());
        Assert.Equal("car-audio", first.GetProperty("service").GetString());
        Assert.Equal("Car audio", first.GetProperty("serviceLabel").GetString());
        Assert.Equal(1, first.GetProperty("partCount").GetInt32());
        Assert.True(first.GetProperty("isActive").GetBoolean());
        Assert.False(items[0].GetProperty("isActive").GetBoolean());
    }

    private async Task<CatalogItem> Item(Seeded seeded)
    {
        await using var db = database.Car();
        return await db.CatalogItems.AsNoTracking().SingleAsync(row => row.Id == seeded.Id);
    }

    private static async Task<JsonElement> GetPrices(AdminSession session, string query = "")
    {
        using var response = await session.Get($"{PricesPath("car")}{query}");
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return await Ok(response);
    }

    [DbFact]
    public async Task The_list_filters_by_text_service_and_state_and_the_text_is_not_a_pattern()
    {
        var session = await SignedIn();
        var make = Name("Flt");
        var audio = await VehiclePriceRows.PriceAsync(database, make, "Civic", "car-audio", 2010, 2015, 1m);
        var security = await VehiclePriceRows.PriceAsync(database, make, "Civic", "security", 2010, 2015, 1m, false);
        var percent = await VehiclePriceRows.PriceAsync(database, make, "100%_Truck", "lighting", 2010, 2015, 1m);

        static Guid[] Ids(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid())];

        Assert.Equal([audio.Id], Ids(await GetPrices(session, $"?q={make}&service=car-audio")));
        Assert.Equal([security.Id], Ids(await GetPrices(session, $"?q={make}&active=off")));
        Assert.Equal(
            new[] { audio.Id, percent.Id }.Order().ToArray(),
            Ids(await GetPrices(session, $"?q={make}&active=on")).Order().ToArray());
        Assert.Equal([percent.Id], Ids(await GetPrices(session, $"?q={Uri.EscapeDataString("100%_")}")));
        Assert.Empty(Ids(await GetPrices(session, $"?q={Uri.EscapeDataString("%")}&service=car-audio&active=off")));
        Assert.Equal([audio.Id], Ids(await GetPrices(session, $"?q={make.ToUpperInvariant()}&service=car-audio")));
    }

    [DbFact]
    public async Task A_bad_service_or_state_in_the_list_is_a_400_keyed_by_its_name()
    {
        var session = await SignedIn();

        using var service = await session.Get($"{PricesPath("car")}?service=jet-pack");
        using var state = await session.Get($"{PricesPath("car")}?active=maybe");

        Assert.Equal(["service"], await ErrorKeys(service));
        Assert.Equal(["active"], await ErrorKeys(state));
    }

    // ---- the detail ----

    [DbFact]
    public async Task The_detail_has_the_parts_with_their_items_and_says_when_the_entry_prices()
    {
        var session = await SignedIn();
        await VehiclePriceRows.SetRateAsync(database, 50m);
        try
        {
            var make = Name("Det");
            var a = await SeedItem(Site.Car, price: 20m);
            var b = await SeedItem(Site.Car, price: 5m);
            var itemA = await Item(a);
            var itemB = await Item(b);
            var price = await VehiclePriceRows.PriceAsync(database, make, "Civic", "car-audio", 2018, 2022, 2m, true, false, (itemB, 3m), (itemA, 1m));

            var detail = await PriceDetail(session, price.Id);

            Assert.Equal(make, detail.GetProperty("make").GetString());
            Assert.Equal(2m, detail.GetProperty("laborHours").GetDecimal());
            Assert.Equal(50m, detail.GetProperty("laborRate").GetDecimal());
            Assert.True(detail.GetProperty("priceable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, detail.GetProperty("reason").ValueKind);
            var parts = detail.GetProperty("parts").EnumerateArray().ToList();
            Assert.Equal(new[] { a.Code, b.Code }.Order(StringComparer.Ordinal).ToArray(), parts.Select(part => part.GetProperty("code").GetString()).ToArray());
            var first = parts.Single(part => part.GetProperty("code").GetString() == a.Code);
            Assert.Equal(20m, first.GetProperty("unitPrice").GetDecimal());
            Assert.Equal(1m, first.GetProperty("quantity").GetDecimal());
            Assert.True(first.GetProperty("isLineable").GetBoolean());
        }
        finally
        {
            await VehiclePriceRows.SetRateAsync(database, null);
        }
    }

    [DbFact]
    public async Task The_detail_says_why_an_entry_would_not_price_now()
    {
        var session = await SignedIn();
        await VehiclePriceRows.SetRateAsync(database, null);
        var made = await SeedItem(Site.Car);
        var off = await SeedItem(Site.Car, active: false);
        var onItem = await Item(made);
        var offItem = await Item(off);
        var noRate = await VehiclePriceRows.PriceAsync(database, Name("Nr"), "Civic", "car-audio", 2018, 2022, 1m, true, false, (onItem, 1m));
        var inactivePart = await VehiclePriceRows.PriceAsync(database, Name("Ip"), "Civic", "car-audio", 2018, 2022, 0m, true, false, (offItem, 1m));

        var noRateDetail = await PriceDetail(session, noRate.Id);
        var inactiveDetail = await PriceDetail(session, inactivePart.Id);

        Assert.False(noRateDetail.GetProperty("priceable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, noRateDetail.GetProperty("laborRate").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(noRateDetail.GetProperty("reason").GetString()));
        Assert.False(inactiveDetail.GetProperty("priceable").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(inactiveDetail.GetProperty("reason").GetString()));
        Assert.False(inactiveDetail.GetProperty("parts")[0].GetProperty("isLineable").GetBoolean());
    }

    [DbFact]
    public async Task The_detail_of_a_missing_entry_is_a_404()
    {
        var session = await SignedIn();

        using var response = await session.Get(PricePath("car", Guid.NewGuid()));

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }

    // ---- create ----

    [DbFact]
    public async Task A_create_makes_an_active_entry_with_its_keys_and_parts_and_an_audit_row()
    {
        var session = await SignedIn();
        var make = Name("Crt");
        var a = await SeedItem(Site.Car);
        var b = await SeedItem(Site.Car);

        using var response = await Post(session, "car", Body($"  {make}  ", "F-150", 2018, 2022, "remote-start", 1.25m, (a.Id, 2m), (b.Id, 1m)));

        var detail = await Ok(response, HttpStatusCode.Created);
        var id = detail.GetProperty("id").GetGuid();
        Assert.EndsWith($"/vehicle-prices/{id}", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.True(detail.GetProperty("isActive").GetBoolean());
        Assert.Equal(make, detail.GetProperty("make").GetString());
        Assert.Equal("Remote start", detail.GetProperty("serviceLabel").GetString());
        var row = (await StoredPrice(id))!;
        Assert.Equal(make.ToLowerInvariant(), row.MakeKey);
        Assert.Equal("f150", row.ModelKey);
        Assert.Equal("F-150", row.Model);
        Assert.Equal(1.25m, row.LaborHours);
        Assert.Equal(2, (await StoredPriceParts(id)).Count);
        var audit = Assert.Single(await AuditFor(AuditActions.VehiclePriceCreate, id.ToString()));
        Assert.Equal(AuditActions.VehiclePriceEntity, audit.EntityType);
        Assert.Equal(Site.Car, audit.Site);
        var data = Data(audit);
        Assert.Equal(make, data.GetProperty("make").GetString());
        Assert.Equal(2, data.GetProperty("partCount").GetInt32());
        Assert.Equal(1.25m, data.GetProperty("laborHours").GetDecimal());
        Assert.Equal(8, data.EnumerateObject().Count());
    }

    [DbFact]
    public async Task A_create_with_labor_only_or_one_part_only_is_fine_and_neither_is_not()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);

        using var laborOnly = await Post(session, "car", Body(Name("Lo"), "Civic", hours: 2m));
        using var partOnly = await Post(session, "car", Body(Name("Po"), "Civic", parts: (item.Id, 1m)));
        using var neither = await Post(session, "car", Body(Name("Ne"), "Civic"));

        await Ok(laborOnly, HttpStatusCode.Created);
        await Ok(partOnly, HttpStatusCode.Created);
        Assert.Equal(["parts"], await ErrorKeys(neither));
    }

    [DbFact]
    public async Task A_bad_body_is_a_400_keyed_by_json_path_and_writes_nothing()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var off = await SeedItem(Site.Car, active: false);
        var body = Body("", new string('m', 61), 1949, 2200, "jet-pack", 10000m, (item.Id, 0m), (item.Id, 1m), (off.Id, 1m));
        ((JsonArray)body["parts"]!).Add(new JsonObject { ["catalogItemId"] = Guid.NewGuid().ToString(), ["quantity"] = 1m });

        using var response = await Post(session, "car", body);

        var keys = await ErrorKeys(response);
        foreach (var key in new[]
        {
            "make", "model", "yearFrom", "yearTo", "service", "laborHours", "parts[0].quantity", "parts[1].catalogItemId",
            "parts[2].catalogItemId", "parts[3].catalogItemId",
        })
        {
            Assert.Contains(key, keys);
        }

        await using var db = database.Car();
        Assert.False(await db.VehiclePrices.AnyAsync(price => price.ModelKey == new string('m', 61)));
    }

    [DbFact]
    public async Task A_part_from_the_other_site_is_a_400_on_its_own_id()
    {
        var session = await SignedIn();
        var lanItem = await SeedItem(Site.Lan);

        using var response = await Post(session, "car", Body(Name("Ln"), "Civic", parts: (lanItem.Id, 1m)));

        Assert.Contains("parts[0].catalogItemId", await ErrorKeys(response));
    }

    [DbFact]
    public async Task A_year_range_that_touches_another_entry_of_the_vehicle_and_service_is_a_400_on_year_from_inactive_ones_too()
    {
        var session = await SignedIn();
        var make = Name("Ovl");
        var item = await SeedItem(Site.Car);
        await VehiclePriceRows.PriceAsync(database, make, "Civic", "car-audio", 2018, 2022, 1m, active: false);

        using var inside = await Post(session, "car", Body(make.ToUpperInvariant(), "CIVIC", 2020, 2024, parts: (item.Id, 1m)));
        using var touching = await Post(session, "car", Body(make, "Civic", 2022, 2023, parts: (item.Id, 1m)));
        using var before = await Post(session, "car", Body(make, "Civic", 2015, 2017, parts: (item.Id, 1m)));
        using var otherService = await Post(session, "car", Body(make, "Civic", 2018, 2022, "security", parts: (item.Id, 1m)));
        using var otherModel = await Post(session, "car", Body(make, "Accord", 2018, 2022, parts: (item.Id, 1m)));

        var message = Assert.Single(await ErrorsOf(inside, "yearFrom"));
        Assert.Equal($"2018–2022 {make} Civic (Car audio) already has a price.", message);
        Assert.Single(await ErrorsOf(touching, "yearFrom"));
        await Ok(before, HttpStatusCode.Created);
        await Ok(otherService, HttpStatusCode.Created);
        await Ok(otherModel, HttpStatusCode.Created);
    }

    [DbFact]
    public async Task Two_creates_of_overlapping_years_at_once_leave_one_entry()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var make = Name("Race");
        var item = await SeedItem(Site.Car);

        var calls = await Task.WhenAll(
            Post(first, "car", Body(make, "Civic", 2018, 2022, parts: (item.Id, 1m))),
            Post(second, "car", Body(make, "Civic", 2020, 2024, parts: (item.Id, 1m))));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.BadRequest], calls.Select(call => call.StatusCode).Order().ToArray());
        await using var db = database.Car();
        Assert.Equal(1, await db.VehiclePrices.CountAsync(price => price.Make == make));
        foreach (var call in calls)
        {
            call.Dispose();
        }
    }

    // ---- replace ----

    [DbFact]
    public async Task A_put_replaces_every_field_and_the_whole_parts_list_and_moves_the_version()
    {
        var session = await SignedIn();
        var make = Name("Put");
        var a = await SeedItem(Site.Car);
        var b = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(make, "Civic", 2018, 2022, "car-audio", 1m, (a.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("updatedAt").GetDateTimeOffset();

        using var response = await PutPrice(session, "car", id, WithVersion(Body(make, "Accord", 2019, 2021, "security", 3m, (b.Id, 4m)), version));

        var detail = await Ok(response);
        Assert.Equal("Accord", detail.GetProperty("model").GetString());
        Assert.True(detail.GetProperty("updatedAt").GetDateTimeOffset() > version);
        Assert.Equal([(b.Id, 4m)], await StoredPriceParts(id));
        var row = (await StoredPrice(id))!;
        Assert.Equal("accord", row.ModelKey);
        Assert.Equal("security", row.Service);
        var audit = Assert.Single(await AuditFor(AuditActions.VehiclePriceUpdate, id.ToString()));
        Assert.Equal(3m, Data(audit).GetProperty("laborHours").GetDecimal());
    }

    [DbFact]
    public async Task A_put_that_changes_nothing_is_a_200_with_no_write_and_no_audit_row()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Nop"), "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("updatedAt").GetDateTimeOffset();
        var make = created.GetProperty("make").GetString()!;

        using var response = await PutPrice(session, "car", id, WithVersion(Body(make, "Civic", parts: (item.Id, 1m)), version));

        var detail = await Ok(response);
        Assert.Equal(version, detail.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Empty(await AuditFor(AuditActions.VehiclePriceUpdate, id.ToString()));
    }

    [DbFact]
    public async Task A_put_from_an_old_version_is_a_409_and_changes_nothing()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Old"), "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("updatedAt").GetDateTimeOffset();
        var make = created.GetProperty("make").GetString()!;
        using var first = await PutPrice(session, "car", id, WithVersion(Body(make, "Civic", hours: 1m, parts: (item.Id, 1m)), version));
        await Ok(first);

        using var stale = await PutPrice(session, "car", id, WithVersion(Body(make, "Civic", hours: 9m, parts: (item.Id, 1m)), version));

        Assert.Contains("reload", await DetailOf(stale, HttpStatusCode.Conflict), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1m, (await StoredPrice(id))!.LaborHours);
    }

    [DbFact]
    public async Task A_put_without_the_version_is_a_400_and_one_for_a_missing_entry_a_404()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Ver"), "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        using var unversioned = await PutPrice(session, "car", id, Body("A", "B", parts: (item.Id, 1m)));
        using var missing = await PutPrice(session, "car", Guid.NewGuid(), WithVersion(Body("A", "B", parts: (item.Id, 1m)), DateTimeOffset.UtcNow));

        Assert.Contains("expectedUpdatedAt", await ErrorKeys(unversioned));
        await FormsHost.AssertProblem(missing, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_put_may_keep_its_own_years_but_not_move_into_another_entrys()
    {
        var session = await SignedIn();
        var make = Name("Mov");
        var item = await SeedItem(Site.Car);
        var older = await Ok(await Post(session, "car", Body(make, "Civic", 2010, 2015, parts: (item.Id, 1m))), HttpStatusCode.Created);
        await Ok(await Post(session, "car", Body(make, "Civic", 2016, 2020, parts: (item.Id, 1m))), HttpStatusCode.Created);
        var olderId = older.GetProperty("id").GetGuid();
        var olderVersion = older.GetProperty("updatedAt").GetDateTimeOffset();

        using var narrower = await PutPrice(session, "car", olderId, WithVersion(Body(make, "Civic", 2011, 2015, parts: (item.Id, 1m)), olderVersion));
        var narrowed = await Ok(narrower);
        using var into = await PutPrice(
            session,
            "car",
            olderId,
            WithVersion(Body(make, "Civic", 2011, 2016, parts: (item.Id, 1m)), narrowed.GetProperty("updatedAt").GetDateTimeOffset()));

        Assert.Equal($"2016–2020 {make} Civic (Car audio) already has a price.", Assert.Single(await ErrorsOf(into, "yearFrom")));
        Assert.Equal(2015, (await StoredPrice(olderId))!.YearTo);
    }

    // ---- turn on or off, delete ----

    [DbFact]
    public async Task The_active_switch_is_audited_a_no_op_is_a_200_and_a_stale_version_a_409()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Act"), "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("updatedAt").GetDateTimeOffset();

        using var same = await Active(session, "car", id, true, version);
        var unchanged = await Ok(same);
        Assert.Equal(version, unchanged.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Empty(await AuditFor(AuditActions.VehiclePriceActive, id.ToString()));

        using var off = await Active(session, "car", id, false, version);
        var turnedOff = await Ok(off);
        Assert.False(turnedOff.GetProperty("isActive").GetBoolean());
        Assert.True(turnedOff.GetProperty("updatedAt").GetDateTimeOffset() > version);
        var audit = Assert.Single(await AuditFor(AuditActions.VehiclePriceActive, id.ToString()));
        Assert.False(Data(audit).GetProperty("isActive").GetBoolean());

        using var stale = await Active(session, "car", id, true, version);
        Assert.Contains("reload", await DetailOf(stale, HttpStatusCode.Conflict), StringComparison.OrdinalIgnoreCase);
        Assert.False((await StoredPrice(id))!.IsActive);
    }

    [DbFact]
    public async Task A_body_without_the_switch_or_the_version_names_both()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Act2"), "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        using var response = await session.Send(HttpMethod.Patch, $"{PricePath("car", id)}/active", new JsonObject(), true);

        Assert.Equal(["isActive", "expectedUpdatedAt"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task A_turned_off_entry_still_blocks_its_years_until_it_is_deleted()
    {
        var session = await SignedIn();
        var make = Name("Off");
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(make, "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        using var off = await Active(session, "car", id, false, created.GetProperty("updatedAt").GetDateTimeOffset());
        var turnedOff = await Ok(off);

        using var blocked = await Post(session, "car", Body(make, "Civic", parts: (item.Id, 1m)));
        using var removed = await Remove(session, "car", id, turnedOff.GetProperty("updatedAt").GetDateTimeOffset());
        using var allowed = await Post(session, "car", Body(make, "Civic", parts: (item.Id, 1m)));

        Assert.Single(await ErrorsOf(blocked, "yearFrom"));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await Ok(allowed, HttpStatusCode.Created);
    }

    [DbFact]
    public async Task A_delete_removes_the_entry_and_its_parts_audits_it_and_keeps_the_catalog_items()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Del"), "Civic", hours: 1m, parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        using var response = await Remove(session, "car", id, created.GetProperty("updatedAt").GetDateTimeOffset());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await StoredPrice(id));
        Assert.Empty(await StoredPriceParts(id));
        Assert.Equal(item.Id, (await Item(item)).Id);
        var audit = Assert.Single(await AuditFor(AuditActions.VehiclePriceDelete, id.ToString()));
        Assert.Equal(1, Data(audit).GetProperty("partCount").GetInt32());
        using var again = await session.Get(PricePath("car", id));
        await FormsHost.AssertProblem(again, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_delete_from_an_old_version_is_a_409_and_a_missing_entry_a_404()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Del2"), "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("updatedAt").GetDateTimeOffset();
        using var off = await Active(session, "car", id, false, version);
        await Ok(off);

        using var stale = await Remove(session, "car", id, version);
        using var missing = await Remove(session, "car", Guid.NewGuid(), version);

        Assert.Contains("reload", await DetailOf(stale, HttpStatusCode.Conflict), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await StoredPrice(id));
        await FormsHost.AssertProblem(missing, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_delete_without_the_version_is_a_400()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", Body(Name("Del3"), "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        using var response = await session.Send(HttpMethod.Delete, PricePath("car", id), new JsonObject(), true);

        Assert.Equal(["expectedUpdatedAt"], await ErrorKeys(response));
        Assert.NotNull(await StoredPrice(id));
    }

    // ---- the catalog ----

    [DbFact]
    public async Task A_catalog_item_a_price_uses_cannot_be_deleted_and_the_detail_and_list_say_so()
    {
        var super = await SignedInSuper();
        var made = await SeedItem(Site.Car);
        var make = Name("Use");
        var price = await VehiclePriceRows.PriceAsync(database, make, "Civic", "car-audio", 2018, 2022, 0m, true, false, (await Item(made), 1m));

        using var response = await Delete(super, "car", made.Id, made.UpdatedAt);

        var detail = await DetailOf(response, HttpStatusCode.Conflict);
        Assert.Contains($"2018–2022 {make} Civic (Car audio)", detail, StringComparison.Ordinal);
        Assert.NotNull(await StoredPrice(price.Id));
        Assert.Equal(made.Id, (await Item(made)).Id);
        var item = await GetDetail(super, "car", made.Id);
        Assert.Contains(make, item.GetProperty("deleteBlockedReason").GetString(), StringComparison.Ordinal);
        var list = await GetList(super, "car", $"?q={made.Code}");
        Assert.False(ItemOf(list, made.Code).GetProperty("canDelete").GetBoolean());
    }

    [DbFact]
    public async Task Once_the_price_is_deleted_the_item_can_be_deleted()
    {
        var super = await SignedInSuper();
        var made = await SeedItem(Site.Car);
        var price = await VehiclePriceRows.PriceAsync(database, Name("Free"), "Civic", "car-audio", 2018, 2022, 0m, true, false, (await Item(made), 1m));
        using var removed = await Remove(super, "car", price.Id, price.UpdatedAt);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        using var response = await Delete(super, "car", made.Id, made.UpdatedAt);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [DbFact]
    public async Task Turning_an_item_off_is_allowed_and_the_entry_then_says_it_does_not_price()
    {
        var super = await SignedInSuper();
        var made = await SeedItem(Site.Car);
        var price = await VehiclePriceRows.PriceAsync(database, Name("Offi"), "Civic", "car-audio", 2018, 2022, 0m, true, false, (await Item(made), 1m));

        using var off = await SetActive(super, "car", made.Id, false, made.UpdatedAt);
        var detail = await PriceDetail(super, price.Id);

        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False(detail.GetProperty("priceable").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(detail.GetProperty("reason").GetString()));
    }

    [DbFact]
    public async Task A_delete_of_an_item_and_a_save_that_names_it_take_turns_and_never_end_as_a_500()
    {
        var super = await SignedInSuper();
        var admin = await SignedIn();
        var made = await SeedItem(Site.Car);
        var make = Name("Turn");

        var calls = await Task.WhenAll(
            Delete(super, "car", made.Id, made.UpdatedAt),
            Post(admin, "car", Body(make, "Civic", parts: (made.Id, 1m))));

        var deleted = calls[0].StatusCode;
        var saved = calls[1].StatusCode;
        // Either the save came first (a 201, and the delete finds the part: a 409) or the delete did (a 204, and the save finds the
        // item gone: a 400). Never both, never a 500.
        Assert.True(
            (deleted == HttpStatusCode.Conflict && saved == HttpStatusCode.Created) || (deleted == HttpStatusCode.NoContent && saved == HttpStatusCode.BadRequest),
            $"delete {(int)deleted}, save {(int)saved}");
        await using var db = database.Car();
        var itemExists = await db.CatalogItems.AnyAsync(item => item.Id == made.Id);
        var priceExists = await db.VehiclePrices.AnyAsync(price => price.Make == make);
        Assert.NotEqual(itemExists, !priceExists);
        foreach (var call in calls)
        {
            call.Dispose();
        }
    }

    // ---- the install time adjustment ----

    private static JsonObject WithAdjust(JsonObject body, JsonNode? minutes)
    {
        body["installMinutesAdjust"] = minutes;
        return body;
    }

    [DbFact]
    public async Task An_entry_with_no_adjustment_sent_has_0_and_one_that_is_sent_is_stored_listed_and_audited()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var plainMake = Name("Adj0");
        var make = Name("Adj1");

        var plain = await Ok(await Post(session, "car", Body(plainMake, "Civic", parts: (item.Id, 1m))), HttpStatusCode.Created);
        var created = await Ok(await Post(session, "car", WithAdjust(Body(make, "Civic", parts: (item.Id, 1m)), 30)), HttpStatusCode.Created);

        Assert.Equal(0, plain.GetProperty("installMinutesAdjust").GetInt32());
        Assert.Equal(30, created.GetProperty("installMinutesAdjust").GetInt32());
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(30, (await StoredPrice(id))!.InstallMinutesAdjust);
        Assert.Equal(30, Data(Assert.Single(await AuditFor(AuditActions.VehiclePriceCreate, id.ToString()))).GetProperty("installMinutesAdjust").GetInt32());
        using var list = await session.Get($"{PricesPath("car")}?q={make}");
        var items = (await Ok(list)).GetProperty("items");
        Assert.Equal(30, Assert.Single(items.EnumerateArray()).GetProperty("installMinutesAdjust").GetInt32());
    }

    [DbTheory]
    [InlineData(-240)]
    [InlineData(-15)]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(240)]
    public async Task The_edges_and_steps_of_an_adjustment_are_saved(int minutes)
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);

        using var response = await Post(session, "car", WithAdjust(Body(Name("Edge"), "Civic", parts: (item.Id, 1m)), minutes));

        Assert.Equal(minutes, (await Ok(response, HttpStatusCode.Created)).GetProperty("installMinutesAdjust").GetInt32());
    }

    [DbTheory]
    [InlineData("-255")]
    [InlineData("-241")]
    [InlineData("241")]
    [InlineData("255")]
    [InlineData("7")]
    [InlineData("-7")]
    [InlineData("22.5")]
    [InlineData("7922816251426433759354395033")]
    public async Task An_adjustment_off_the_steps_or_out_of_range_is_a_400_on_its_field_and_makes_nothing(string minutes)
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var make = Name("Bad");

        using var response = await Post(session, "car", WithAdjust(Body(make, "Civic", parts: (item.Id, 1m)), JsonNode.Parse(minutes)));

        Assert.Equal(["installMinutesAdjust"], await ErrorKeys(response));
        await using var db = database.Car();
        Assert.False(await db.VehiclePrices.AnyAsync(price => price.Make == make));
    }

    [DbFact]
    public async Task An_adjustment_alone_is_not_an_entry_and_one_sent_as_text_is_a_400()
    {
        var session = await SignedIn();

        using var alone = await Post(session, "car", WithAdjust(Body(Name("Alone"), "Civic"), 60));
        using var text = await Post(session, "car", WithAdjust(Body(Name("Text"), "Civic", hours: 1m), "60"));

        Assert.Equal(["parts"], await ErrorKeys(alone));
        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
    }

    [DbFact]
    public async Task A_put_changes_the_adjustment_alone_is_a_write_and_an_omitted_one_resets_it_to_0()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", WithAdjust(Body(Name("Mv"), "Civic", parts: (item.Id, 1m)), 30)), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var make = created.GetProperty("make").GetString()!;
        var version = created.GetProperty("updatedAt").GetDateTimeOffset();

        var same = await Ok(await PutPrice(session, "car", id, WithVersion(WithAdjust(Body(make, "Civic", parts: (item.Id, 1m)), 30), version)));
        Assert.Equal(version, same.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Empty(await AuditFor(AuditActions.VehiclePriceUpdate, id.ToString()));

        var moved = await Ok(await PutPrice(session, "car", id, WithVersion(WithAdjust(Body(make, "Civic", parts: (item.Id, 1m)), -60), version)));
        Assert.Equal(-60, moved.GetProperty("installMinutesAdjust").GetInt32());
        Assert.True(moved.GetProperty("updatedAt").GetDateTimeOffset() > version);
        Assert.Equal(-60, Data(Assert.Single(await AuditFor(AuditActions.VehiclePriceUpdate, id.ToString()))).GetProperty("installMinutesAdjust").GetInt32());

        var reset = await Ok(await PutPrice(session, "car", id, WithVersion(Body(make, "Civic", parts: (item.Id, 1m)), moved.GetProperty("updatedAt").GetDateTimeOffset())));
        Assert.Equal(0, reset.GetProperty("installMinutesAdjust").GetInt32());
        Assert.Equal(0, (await StoredPrice(id))!.InstallMinutesAdjust);
    }

    [DbFact]
    public async Task An_entry_that_cannot_be_priced_still_has_its_adjustment_in_the_detail()
    {
        var session = await SignedIn();
        var item = await SeedItem(Site.Car);
        var created = await Ok(await Post(session, "car", WithAdjust(Body(Name("Np"), "Civic", parts: (item.Id, 1m)), 45)), HttpStatusCode.Created);
        await using (var car = database.Car())
        {
            await car.CatalogItems.Where(row => row.Id == item.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.IsActive, false));
        }


        var detail = await PriceDetail(session, created.GetProperty("id").GetGuid());

        Assert.False(detail.GetProperty("priceable").GetBoolean());
        Assert.Equal(45, detail.GetProperty("installMinutesAdjust").GetInt32());
    }
}
