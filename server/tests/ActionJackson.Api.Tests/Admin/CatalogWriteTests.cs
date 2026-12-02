using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// Making, editing and turning an item on or off. A test that changes a seeded item puts it back.
[Collection(CatalogCollection.Name)]
public class CatalogWriteTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    // ---- create ----

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task An_admin_makes_an_item_and_gets_its_detail(string site)
    {
        var session = await SignedIn();
        var code = Code();
        var body = NewItem(code, 33.33m, "PerFoot");
        body["materialCost"] = 1.25m;
        body["costUnitType"] = "PerFoot";
        body["laborHours"] = 0.5m;
        body["purchaseUrl"] = "https://example.com/p?x=1";
        body["sortOrder"] = 7;

        using var response = await Create(session, site, body);

        var detail = await Ok(response, HttpStatusCode.Created);
        Assert.Equal(code, detail.GetProperty("code").GetString());
        Assert.Equal(33.33m, detail.GetProperty("price").GetDecimal());
        Assert.Equal("PerFoot", detail.GetProperty("unitType").GetString());
        Assert.Equal(1.25m, detail.GetProperty("materialCost").GetDecimal());
        Assert.Equal("PerFoot", detail.GetProperty("costUnitType").GetString());
        Assert.Equal(0.5m, detail.GetProperty("laborHours").GetDecimal());
        Assert.Equal("https://example.com/p?x=1", detail.GetProperty("purchaseUrl").GetString());
        Assert.Equal(7, detail.GetProperty("sortOrder").GetInt32());
        Assert.True(detail.GetProperty("isActive").GetBoolean());
        Assert.False(detail.GetProperty("protected").GetBoolean());
        Assert.False(detail.GetProperty("seeded").GetBoolean());
        Assert.Empty(detail.GetProperty("components").EnumerateArray());
        Assert.Equal($"/api/admin/{site}/catalog/{detail.GetProperty("id").GetGuid()}", response.Headers.Location?.OriginalString);

        // Each site's own table: the other site has no such item.
        var other = site == "lan" ? Site.Car : Site.Lan;
        await using var db = Open(other);
        Assert.False(await db.CatalogItems.AnyAsync(item => item.Code == code));
    }

    [DbFact]
    public async Task A_new_item_writes_one_audit_row_with_its_code_and_price()
    {
        var session = await SignedIn();
        var code = Code();

        using var response = await Create(session, "lan", NewItem(code, 8m));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var row = Assert.Single(await AuditFor(AuditActions.CatalogCreate, code));
        Assert.Equal(AuditActions.CatalogEntity, row.EntityType);
        Assert.Equal(Site.Lan, row.Site);
        Assert.Equal(session.Client, row.Ip);
        Assert.Equal(8m, Data(row).GetProperty("price").GetDecimal());
        Assert.Equal(code, Data(row).GetProperty("code").GetString());
    }

    [DbFact]
    public async Task A_code_that_is_taken_is_a_400_on_the_code_and_the_item_is_not_changed()
    {
        var session = await SignedIn();
        var taken = await SeedItem(Site.Lan, price: 5m);

        using var response = await Create(session, "lan", NewItem(taken.Code, 99m));

        Assert.Single(await ErrorsOf(response, "code"));
        Assert.Equal(5m, (await Stored(Site.Lan, taken.Id)).Price);
    }

    [DbFact]
    public async Task A_seeded_code_cannot_be_made_again()
    {
        var session = await SignedIn();

        using var response = await Create(session, "lan", NewItem("CAMERA-INSTALL", 1m));

        Assert.Single(await ErrorsOf(response, "code"));
    }

    [DbFact]
    public async Task The_same_code_can_be_used_on_both_sites()
    {
        var session = await SignedIn();
        var code = Code();

        using var lan = await Create(session, "lan", NewItem(code));
        using var car = await Create(session, "car", NewItem(code));

        Assert.Equal(HttpStatusCode.Created, lan.StatusCode);
        Assert.Equal(HttpStatusCode.Created, car.StatusCode);
    }

    [DbFact]
    public async Task Two_requests_for_one_code_make_one_item_and_a_400()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var code = Code();

        var calls = await Task.WhenAll(
            Create(first, "lan", NewItem(code, 1m)),
            Create(second, "lan", NewItem(code, 2m)));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.BadRequest],
            calls.Select(call => call.StatusCode).Order().ToArray());
        var rejected = calls.Single(call => call.StatusCode == HttpStatusCode.BadRequest);
        Assert.Single(await ErrorsOf(rejected, "code"));
        await using var db = database.Lan();
        Assert.Equal(1, await db.CatalogItems.CountAsync(item => item.Code == code));
        foreach (var call in calls)
        {
            call.Dispose();
        }
    }

    [DbTheory]
    [InlineData("a-lower")]
    [InlineData("DEPOSIT-EXTRA")]
    [InlineData("X")]
    [InlineData("HAS SPACE")]
    [InlineData("UNDER_SCORE")]
    [InlineData("-LEADING")]
    public async Task A_code_that_is_not_allowed_is_a_400_on_the_code(string code)
    {
        var session = await SignedIn();

        using var response = await Create(session, "lan", NewItem(code));

        Assert.Single(await ErrorsOf(response, "code"));
    }

    [DbFact]
    public async Task A_code_of_40_characters_is_made_and_one_of_41_is_not()
    {
        var session = await SignedIn();
        var long40 = ("T" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"))[..40].ToUpperInvariant();

        using var ok = await Create(session, "lan", NewItem(long40));
        using var tooLong = await Create(session, "lan", NewItem(long40 + "A"));

        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Single(await ErrorsOf(tooLong, "code"));
    }

    [DbFact]
    public async Task A_new_item_cannot_be_a_threshold()
    {
        var session = await SignedIn();

        using var response = await Create(session, "lan", NewItem(Code(), 1m, "Threshold"));

        Assert.Single(await ErrorsOf(response, "unitType"));
    }

    [DbFact]
    public async Task A_price_with_three_decimals_or_over_the_limit_is_a_400_and_no_item_is_made()
    {
        var session = await SignedIn();
        var code = Code();
        var codeTwo = Code();

        using var decimals = await Create(session, "lan", NewItem(code, 1.005m));
        using var huge = await Create(session, "lan", NewItem(codeTwo, 1000000.01m));

        Assert.Single(await ErrorsOf(decimals, "price"));
        Assert.Single(await ErrorsOf(huge, "price"));
        await using var db = database.Lan();
        Assert.False(await db.CatalogItems.AnyAsync(item => item.Code == code || item.Code == codeTwo));
    }

    [DbFact]
    public async Task Every_bad_field_is_named_in_one_answer()
    {
        var session = await SignedIn();
        var body = NewItem("bad code", -1m, "perunit");
        body["name"] = " ";
        body["purchaseUrl"] = "javascript:alert(1)";

        using var response = await Create(session, "lan", body);

        Assert.Equal(["code", "name", "unitType", "price", "purchaseUrl"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task A_create_without_the_antiforgery_token_makes_nothing()
    {
        var session = await SignedIn();
        var code = Code();

        using var response = await session.Send(HttpMethod.Post, CatalogPath("lan"), NewItem(code), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = database.Lan();
        Assert.False(await db.CatalogItems.AnyAsync(item => item.Code == code));
    }

    [DbFact]
    public async Task A_body_that_is_not_json_or_has_the_wrong_types_is_a_4xx()
    {
        var session = await SignedIn();
        var body = NewItem(Code());
        body["price"] = "12.50";

        using var text = await Create(session, "lan", body);
        using var plain = await session.Send(HttpMethod.Post, CatalogPath("lan"), null, true);

        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        Assert.True((int)plain.StatusCode is >= 400 and < 500);
    }

    // ---- update ----

    [DbFact]
    public async Task An_edit_changes_the_fields_moves_the_version_and_audits_what_changed()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan, price: 10m);
        var before = await GetDetail(session, "lan", made.Id);
        var body = EditOf(before);
        body["name"] = "Renamed";
        body["price"] = 12.75m;
        body["laborHours"] = 1.5m;
        body["purchaseUrl"] = "https://example.com/new";

        using var response = await Put(session, "lan", made.Id, body);

        var detail = await Ok(response);
        Assert.Equal("Renamed", detail.GetProperty("name").GetString());
        Assert.Equal(12.75m, detail.GetProperty("price").GetDecimal());
        Assert.Equal(1.5m, detail.GetProperty("laborHours").GetDecimal());
        Assert.True(detail.GetProperty("updatedAt").GetDateTimeOffset() > VersionOf(before));
        Assert.Equal(made.Code, detail.GetProperty("code").GetString());

        var row = Assert.Single(await AuditFor(AuditActions.CatalogUpdate, made.Code));
        var data = Data(row);
        Assert.Equal(made.Code, data.GetProperty("code").GetString());
        Assert.Equal(["name", "price", "laborHours", "purchaseUrl"], data.GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(10m, data.GetProperty("fromPrice").GetDecimal());
        Assert.Equal(12.75m, data.GetProperty("toPrice").GetDecimal());
        Assert.DoesNotContain("Renamed", row.Data, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task An_edit_that_changes_nothing_is_a_200_with_no_write_and_no_audit_row()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);
        var before = await GetDetail(session, "lan", made.Id);

        using var response = await Put(session, "lan", made.Id, EditOf(before));

        var detail = await Ok(response);
        Assert.Equal(VersionOf(before), detail.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Empty(await AuditFor(AuditActions.CatalogUpdate, made.Code));
    }

    [DbFact]
    public async Task An_edit_from_an_old_version_is_a_409_and_changes_nothing()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan, price: 10m);
        var before = await GetDetail(session, "lan", made.Id);
        var first = EditOf(before);
        first["price"] = 11m;
        using var win = await Put(session, "lan", made.Id, first);
        Assert.Equal(HttpStatusCode.OK, win.StatusCode);

        var stale = EditOf(before);
        stale["price"] = 99m;
        using var lose = await Put(session, "lan", made.Id, stale);

        var detail = await DetailOf(lose, HttpStatusCode.Conflict);
        Assert.Contains("reload", detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(11m, (await Stored(Site.Lan, made.Id)).Price);
    }

    [DbFact]
    public async Task Two_edits_from_one_version_leave_one_winner_and_a_409()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var made = await SeedItem(Site.Lan, price: 10m);
        var before = await GetDetail(first, "lan", made.Id);
        var one = EditOf(before);
        one["price"] = 21m;
        var two = EditOf(before);
        two["price"] = 22m;

        var calls = await Task.WhenAll(Put(first, "lan", made.Id, one), Put(second, "lan", made.Id, two));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], calls.Select(call => call.StatusCode).Order().ToArray());
        Assert.Contains((await Stored(Site.Lan, made.Id)).Price, new[] { 21m, 22m });
        foreach (var call in calls)
        {
            call.Dispose();
        }
    }

    [DbFact]
    public async Task An_edit_of_an_item_that_is_gone_or_on_the_other_site_is_a_404()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);
        var body = EditOf(await GetDetail(session, "lan", made.Id));

        using var missing = await Put(session, "lan", Guid.NewGuid(), body);
        using var wrongSite = await Put(session, "car", made.Id, body);

        await FormsHost.AssertProblem(missing, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(wrongSite, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_code_in_an_edit_that_is_not_the_items_own_is_refused()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);
        var body = EditOf(await GetDetail(session, "lan", made.Id));
        body["code"] = Code();

        using var response = await Put(session, "lan", made.Id, body);

        Assert.Single(await ErrorsOf(response, "code"));
        Assert.Equal(made.Code, (await Stored(Site.Lan, made.Id)).Code);
    }

    [DbFact]
    public async Task The_items_own_code_in_an_edit_is_fine()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);
        var body = EditOf(await GetDetail(session, "lan", made.Id));
        body["code"] = made.Code;
        body["name"] = "Same code";

        using var response = await Put(session, "lan", made.Id, body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [DbFact]
    public async Task A_protected_items_code_cannot_be_changed_and_says_why()
    {
        var session = await SignedIn();
        var id = await IdOf(Site.Lan, "CAT6-RUN");
        var body = EditOf(await GetDetail(session, "lan", id));
        body["code"] = "CAT6-RUN-2";

        using var response = await Put(session, "lan", id, body);

        Assert.Equal(CatalogRules.ProtectedCode, await DetailOf(response, HttpStatusCode.Conflict));
        Assert.Equal("CAT6-RUN", (await Stored(Site.Lan, id)).Code);
    }

    [DbFact]
    public async Task A_protected_items_unit_type_cannot_be_changed_and_says_why()
    {
        var session = await SignedIn();
        var id = await IdOf(Site.Lan, "CAT6-RUN");
        var body = EditOf(await GetDetail(session, "lan", id));
        body["unitType"] = "PerFoot";

        using var response = await Put(session, "lan", id, body);

        Assert.Equal(CatalogRules.ProtectedUnitType, await DetailOf(response, HttpStatusCode.Conflict));
        Assert.Equal(CatalogUnitType.PerRun, (await Stored(Site.Lan, id)).UnitType);
    }

    [DbFact]
    public async Task A_protected_items_price_can_change_and_the_public_calculator_answers_the_new_price_at_once()
    {
        var session = await SignedIn();
        var id = await IdOf(Site.Lan, "CAT6-RUN");
        var before = await GetDetail(session, "lan", id);
        var body = EditOf(before);
        body["price"] = 101.5m;
        try
        {
            using var response = await Put(session, "lan", id, body);
            Assert.Equal(101.5m, (await Ok(response)).GetProperty("price").GetDecimal());

            using var calculate = await host.Forms.Post("/api/lan/quotes/calculate", Forms.Calculate(), FormsHost.NewClient());

            Assert.Equal(HttpStatusCode.OK, calculate.StatusCode);
            var priced = await AdminSession.Json(calculate);
            var cat6 = priced.GetProperty("lines").EnumerateArray().Single(line => line.GetProperty("code").GetString() == "CAT6-RUN");
            Assert.Equal(101.5m, cat6.GetProperty("unitPrice").GetDecimal());
        }
        finally
        {
            await using var db = database.Lan();
            await db.CatalogItems.Where(item => item.Id == id).ExecuteUpdateAsync(set => set.SetProperty(item => item.Price, 100m));
        }
    }

    [DbFact]
    public async Task The_drops_deposit_keeps_its_threshold_and_both_can_change()
    {
        var session = await SignedIn();
        var id = await IdOf(Site.Lan, "DEPOSIT-DROPS");
        var before = await GetDetail(session, "lan", id);
        try
        {
            var missing = EditOf(before);
            missing["thresholdAmount"] = null;
            using var refused = await Put(session, "lan", id, missing);
            Assert.Single(await ErrorsOf(refused, "thresholdAmount"));

            var body = EditOf(before);
            body["price"] = 25m;
            body["thresholdAmount"] = 150m;
            using var response = await Put(session, "lan", id, body);

            var detail = await Ok(response);
            Assert.Equal(25m, detail.GetProperty("price").GetDecimal());
            Assert.Equal(150m, detail.GetProperty("thresholdAmount").GetDecimal());
            Assert.Equal("Threshold", detail.GetProperty("unitType").GetString());

            using var pricing = await host.Forms.Get("/api/lan/quotes/pricing", FormsHost.NewClient());
            var drops = (await AdminSession.Json(pricing)).GetProperty("dropsOnly");
            Assert.Equal(150m, drops.GetProperty("depositThreshold").GetDecimal());
            Assert.Equal(25m, drops.GetProperty("depositAmount").GetDecimal());
        }
        finally
        {
            await using var db = database.Lan();
            await db.CatalogItems.Where(item => item.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Price, 20m).SetProperty(item => item.ThresholdAmount, 100m));
        }
    }

    [DbFact]
    public async Task An_item_that_is_not_a_threshold_cannot_be_given_a_threshold_amount_or_become_one()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);
        var before = await GetDetail(session, "lan", made.Id);
        var amount = EditOf(before);
        amount["thresholdAmount"] = 5m;
        var become = EditOf(before);
        become["unitType"] = "Threshold";
        become["thresholdAmount"] = 5m;

        using var first = await Put(session, "lan", made.Id, amount);
        using var second = await Put(session, "lan", made.Id, become);

        Assert.Single(await ErrorsOf(first, "thresholdAmount"));
        Assert.Single(await ErrorsOf(second, "unitType"));
    }

    [DbFact]
    public async Task A_unit_type_of_an_item_that_is_not_protected_can_change()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);
        var body = EditOf(await GetDetail(session, "lan", made.Id));
        body["unitType"] = "FlatFee";

        using var response = await Put(session, "lan", made.Id, body);

        Assert.Equal("FlatFee", (await Ok(response)).GetProperty("unitType").GetString());
    }

    [DbFact]
    public async Task An_edit_with_a_bad_field_is_a_400_and_writes_nothing()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan, price: 10m);
        var body = EditOf(await GetDetail(session, "lan", made.Id));
        body["price"] = 0.001m;
        body["category"] = "";
        body["sortOrder"] = 10000;

        using var response = await Put(session, "lan", made.Id, body);

        Assert.Equal(["category", "price", "sortOrder"], await ErrorKeys(response));
        Assert.Equal(10m, (await Stored(Site.Lan, made.Id)).Price);
    }

    [DbFact]
    public async Task An_edit_that_clears_the_optional_fields_stores_none()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);
        var set = EditOf(await GetDetail(session, "lan", made.Id));
        set["materialCost"] = 2m;
        set["costUnitType"] = "PerUnit";
        set["laborHours"] = 1m;
        set["purchaseUrl"] = "https://example.com";
        using var first = await Put(session, "lan", made.Id, set);
        var clear = EditOf(await Ok(first));
        clear["materialCost"] = null;
        clear["costUnitType"] = null;
        clear["laborHours"] = null;
        clear["purchaseUrl"] = null;

        using var second = await Put(session, "lan", made.Id, clear);

        var detail = await Ok(second);
        foreach (var name in new[] { "materialCost", "costUnitType", "laborHours", "purchaseUrl" })
        {
            Assert.Equal(JsonValueKind.Null, detail.GetProperty(name).ValueKind);
        }
    }

    // ---- turning on and off ----

    [DbFact]
    public async Task An_item_is_turned_off_and_on_and_each_is_audited()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);

        using var off = await SetActive(session, "lan", made.Id, false, made.UpdatedAt);
        var offDetail = await Ok(off);
        using var on = await SetActive(session, "lan", made.Id, true, VersionOf(offDetail));

        Assert.False(offDetail.GetProperty("isActive").GetBoolean());
        Assert.True(offDetail.GetProperty("updatedAt").GetDateTimeOffset() > made.UpdatedAt);
        Assert.True((await Ok(on)).GetProperty("isActive").GetBoolean());
        var rows = await AuditFor(AuditActions.CatalogActive, made.Code);
        Assert.Equal(2, rows.Count);
        Assert.False(Data(rows[0]).GetProperty("to").GetBoolean());
        Assert.True(Data(rows[0]).GetProperty("from").GetBoolean());
        Assert.True(Data(rows[1]).GetProperty("to").GetBoolean());
    }

    [DbFact]
    public async Task A_seeded_item_that_is_not_protected_can_be_turned_off_and_back_on()
    {
        var session = await SignedIn();
        var id = await IdOf(Site.Lan, "LC-KEYSTONE");
        var version = VersionOf(await GetDetail(session, "lan", id));
        try
        {
            using var off = await SetActive(session, "lan", id, false, version);
            Assert.False((await Ok(off)).GetProperty("isActive").GetBoolean());
        }
        finally
        {
            await using var db = database.Lan();
            await db.CatalogItems.Where(item => item.Id == id).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, true));
        }
    }

    [DbTheory]
    [InlineData("CAT6-RUN")]
    [InlineData("DEPOSIT-DROPS")]
    [InlineData("DEPOSIT-WHOLE")]
    [InlineData("LOOSE-TERM")]
    public async Task An_item_the_public_quote_needs_cannot_be_turned_off(string code)
    {
        var session = await SignedIn();
        var id = await IdOf(Site.Lan, code);
        var version = VersionOf(await GetDetail(session, "lan", id));

        using var response = await SetActive(session, "lan", id, false, version);

        Assert.Equal(CatalogRules.ProtectedTurnOff, await DetailOf(response, HttpStatusCode.Conflict));
        Assert.True((await Stored(Site.Lan, id)).IsActive);

        // The public quote still prices.
        using var calculate = await host.Forms.Post("/api/lan/quotes/calculate", Forms.Calculate(), FormsHost.NewClient());
        Assert.Equal(HttpStatusCode.OK, calculate.StatusCode);
    }

    [DbFact]
    public async Task A_needed_item_that_is_off_for_some_other_reason_can_be_turned_on()
    {
        var session = await SignedIn();
        var id = await IdOf(Site.Lan, "FIBER-RUN");
        await using (var db = database.Lan())
        {
            await db.CatalogItems.Where(item => item.Id == id).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, false));
        }

        try
        {
            var version = VersionOf(await GetDetail(session, "lan", id));
            using var response = await SetActive(session, "lan", id, true, version);

            Assert.True((await Ok(response)).GetProperty("isActive").GetBoolean());
        }
        finally
        {
            await using var db = database.Lan();
            await db.CatalogItems.Where(item => item.Id == id).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, true));
        }
    }

    [DbFact]
    public async Task Turning_an_item_to_the_state_it_has_is_a_200_with_no_write_and_no_audit_row()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);

        using var response = await SetActive(session, "lan", made.Id, true, made.UpdatedAt);

        Assert.Equal(made.UpdatedAt, (await Ok(response)).GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Empty(await AuditFor(AuditActions.CatalogActive, made.Code));
    }

    [DbFact]
    public async Task Turning_off_from_an_old_version_is_a_409()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);

        using var response = await SetActive(session, "lan", made.Id, false, made.UpdatedAt.AddMinutes(-1));

        await DetailOf(response, HttpStatusCode.Conflict);
        Assert.True((await Stored(Site.Lan, made.Id)).IsActive);
    }

    [DbFact]
    public async Task A_state_that_is_not_a_boolean_or_a_missing_one_is_a_400()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);

        using var missing = await session.Send(HttpMethod.Patch, $"{ItemPath("lan", made.Id)}/active", new JsonObject { ["expectedUpdatedAt"] = Version(made.UpdatedAt) }, true);
        using var text = await session.Send(HttpMethod.Patch, $"{ItemPath("lan", made.Id)}/active", new JsonObject { ["isActive"] = "false", ["expectedUpdatedAt"] = Version(made.UpdatedAt) }, true);

        Assert.Equal(["isActive"], await ErrorKeys(missing));
        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        Assert.True((await Stored(Site.Lan, made.Id)).IsActive);
    }

    [DbFact]
    public async Task An_item_turned_off_leaves_the_builders_list_and_a_new_one_joins_it()
    {
        var session = await SignedIn();
        var made = await SeedItem(Site.Lan);

        using var before = await session.Get("/api/admin/lan/quotes/builder");
        Assert.Contains(made.Code, (await Ok(before)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));

        using var off = await SetActive(session, "lan", made.Id, false, made.UpdatedAt);
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        using var after = await session.Get("/api/admin/lan/quotes/builder");
        Assert.DoesNotContain(made.Code, (await Ok(after)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
    }
}
