using System.Net;
using System.Text.Json;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// The catalog list and an item's detail, read-only. The seeded lan items are read as seeded: no test of this class changes one.
[Collection(CatalogCollection.Name)]
public class CatalogReadTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    [DbFact]
    public async Task The_list_has_every_seeded_lan_item_with_what_the_editor_needs_to_know_of_it()
    {
        var session = await SignedIn();

        var list = await GetList(session, "lan");

        Assert.Equal("lan", list.GetProperty("site").GetString());
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.True(items.Count >= 21);
        foreach (var code in PriceCodes.All)
        {
            var item = ItemOf(list, code);
            Assert.True(item.GetProperty("protected").GetBoolean(), code);
            Assert.True(item.GetProperty("seeded").GetBoolean(), code);
            Assert.False(item.GetProperty("canDelete").GetBoolean(), code);
        }

        var camera = ItemOf(list, "CAMERA-INSTALL");
        Assert.False(camera.GetProperty("protected").GetBoolean());
        Assert.True(camera.GetProperty("seeded").GetBoolean());
        Assert.False(camera.GetProperty("canDelete").GetBoolean());
        Assert.Equal(150m, camera.GetProperty("price").GetDecimal());
        Assert.Equal("PerUnit", camera.GetProperty("unitType").GetString());
        Assert.True(camera.GetProperty("isActive").GetBoolean());
        Assert.Equal(0, camera.GetProperty("componentCount").GetInt32());
        Assert.Contains("Services", list.GetProperty("categories").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(["PerFoot", "PerRun", "PerUnit", "FlatFee"], list.GetProperty("unitTypes").EnumerateArray().Select(t => t.GetString()));
    }

    [DbFact]
    public async Task The_list_is_ordered_by_category_then_sort_order_then_code()
    {
        var session = await SignedIn();

        var list = await GetList(session, "lan");

        var keys = list.GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("category").GetString()!, item.GetProperty("sortOrder").GetInt32(), item.GetProperty("code").GetString()!))
            .ToList();
        Assert.Equal(
            [.. keys.OrderBy(k => k.Item1, StringComparer.Ordinal).ThenBy(k => k.Item2).ThenBy(k => k.Item3, StringComparer.Ordinal)],
            keys);
    }

    [DbFact]
    public async Task A_new_item_can_be_deleted_by_a_superadmin_only_and_says_so_per_user()
    {
        var made = await SeedItem(Site.Lan);
        var admin = await SignedIn();
        var super = await SignedInSuper();

        var asAdmin = ItemOf(await GetList(admin, "lan"), made.Code);
        var asSuper = ItemOf(await GetList(super, "lan"), made.Code);

        Assert.False(asAdmin.GetProperty("seeded").GetBoolean());
        Assert.False(asAdmin.GetProperty("protected").GetBoolean());
        Assert.False(asAdmin.GetProperty("canDelete").GetBoolean());
        Assert.True(asSuper.GetProperty("canDelete").GetBoolean());
    }

    [DbFact]
    public async Task An_item_that_is_a_part_of_another_cannot_be_deleted_and_counts_are_shown()
    {
        var parent = await SeedItem(Site.Lan);
        var part = await SeedItem(Site.Lan);
        await SeedPart(Site.Lan, parent.Id, part.Id, 2m);
        var super = await SignedInSuper();

        var list = await GetList(super, "lan");

        Assert.Equal(1, ItemOf(list, parent.Code).GetProperty("componentCount").GetInt32());
        Assert.Equal(0, ItemOf(list, part.Code).GetProperty("componentCount").GetInt32());
        Assert.False(ItemOf(list, part.Code).GetProperty("canDelete").GetBoolean());
        Assert.True(ItemOf(list, parent.Code).GetProperty("canDelete").GetBoolean());
    }

    [DbFact]
    public async Task The_list_filters_by_search_state_and_category()
    {
        var token = Code();
        var on = await SeedItem(Site.Lan, $"{token}-ON", category: $"Cat {token}");
        var off = await SeedItem(Site.Lan, $"{token}-OFF", active: false, category: $"Cat {token}");
        var other = await SeedItem(Site.Lan, $"{token}-OTHER", category: $"Other {token}");
        var session = await SignedIn();

        Assert.Equal([off.Code, on.Code, other.Code], Codes(await GetList(session, "lan", $"?q={token.ToLowerInvariant()}")));
        Assert.Equal([on.Code, other.Code], Codes(await GetList(session, "lan", $"?q={token}&active=on")).OrderBy(c => c, StringComparer.Ordinal).ToList());
        Assert.Equal([off.Code], Codes(await GetList(session, "lan", $"?q={token}&active=off")));
        Assert.Equal([off.Code, on.Code], Codes(await GetList(session, "lan", $"?category=cat%20{token.ToLowerInvariant()}")).OrderBy(c => c, StringComparer.Ordinal).ToList());
        Assert.Equal([on.Code], Codes(await GetList(session, "lan", $"?q={token}&category=Cat%20{token}&active=on")));
    }

    [DbFact]
    public async Task A_search_is_text_not_a_pattern()
    {
        var token = Code();
        await SeedItem(Site.Lan, $"{token}-A");
        var session = await SignedIn();

        Assert.Empty(Codes(await GetList(session, "lan", "?q=%25")));
        Assert.Empty(Codes(await GetList(session, "lan", "?q=_")));
        Assert.Single(Codes(await GetList(session, "lan", $"?q={token[..6]}")));
    }

    [DbTheory]
    [InlineData("?active=ON")]
    [InlineData("?active=yes")]
    [InlineData("?active=on&active=off")]
    public async Task A_bad_active_filter_is_a_400_on_its_name(string query)
    {
        var session = await SignedIn();

        using var response = await session.Get($"{CatalogPath("lan")}{query}");

        Assert.Equal(["active"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task A_bad_search_is_a_400_on_its_name()
    {
        var session = await SignedIn();

        using var response = await session.Get($"{CatalogPath("lan")}?q={new string('a', 101)}");

        Assert.Equal(["q"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task Car_has_an_empty_catalog_until_it_gets_items()
    {
        var session = await SignedIn();

        var list = await GetList(session, "car");

        Assert.Equal("car", list.GetProperty("site").GetString());
        Assert.DoesNotContain(Codes(list), code => PriceCodes.All.Contains(code));
    }

    [DbTheory]
    [InlineData("main")]
    [InlineData("Lan")]
    [InlineData("dev")]
    public async Task A_site_that_is_not_lan_or_car_is_a_404(string site)
    {
        var session = await SignedIn();

        using var list = await session.Get(CatalogPath(site));
        using var detail = await session.Get(ItemPath(site, Guid.NewGuid()));

        await FormsHost.AssertProblem(list, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(detail, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task Signed_out_the_catalog_is_a_401()
    {
        using var response = await host.NewSession().Get(CatalogPath("lan"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [DbFact]
    public async Task The_detail_has_every_field_the_parts_and_the_items_that_use_it()
    {
        var parent = await SeedItem(Site.Lan, price: 20m);
        var part = await SeedItem(Site.Lan, price: 3.5m);
        var user = await SeedItem(Site.Lan);
        await SeedPart(Site.Lan, parent.Id, part.Id, 2.5m);
        await SeedPart(Site.Lan, user.Id, parent.Id, 4m);
        var session = await SignedInSuper();

        var detail = await GetDetail(session, "lan", parent.Id);

        Assert.Equal(parent.Code, detail.GetProperty("code").GetString());
        Assert.Equal(20m, detail.GetProperty("price").GetDecimal());
        Assert.Equal("PerUnit", detail.GetProperty("unitType").GetString());
        Assert.Equal(["PerFoot", "PerRun", "PerUnit", "FlatFee"], detail.GetProperty("unitTypes").EnumerateArray().Select(t => t.GetString()));
        Assert.False(detail.GetProperty("protected").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("protectedReason").ValueKind);
        Assert.False(detail.GetProperty("seeded").GetBoolean());
        Assert.False(detail.GetProperty("canDelete").GetBoolean());
        Assert.Contains(user.Code, detail.GetProperty("deleteBlockedReason").GetString());

        var parts = detail.GetProperty("components").EnumerateArray().Single();
        Assert.Equal(part.Id, parts.GetProperty("itemId").GetGuid());
        Assert.Equal(part.Code, parts.GetProperty("code").GetString());
        Assert.Equal(2.5m, parts.GetProperty("quantity").GetDecimal());
        var usedBy = detail.GetProperty("usedBy").EnumerateArray().Single();
        Assert.Equal(user.Id, usedBy.GetProperty("itemId").GetGuid());
        Assert.Equal(4m, usedBy.GetProperty("quantity").GetDecimal());
        Assert.Equal(parent.UpdatedAt, detail.GetProperty("updatedAt").GetDateTimeOffset());
    }

    [DbFact]
    public async Task A_protected_item_says_why_and_a_seeded_one_says_to_turn_it_off()
    {
        var session = await SignedInSuper();

        var cat6 = await GetDetail(session, "lan", await IdOf(Site.Lan, "CAT6-RUN"));
        var camera = await GetDetail(session, "lan", await IdOf(Site.Lan, "CAMERA-INSTALL"));
        var drops = await GetDetail(session, "lan", await IdOf(Site.Lan, "DEPOSIT-DROPS"));

        Assert.True(cat6.GetProperty("protected").GetBoolean());
        Assert.Equal(CatalogRules.ProtectedReason, cat6.GetProperty("protectedReason").GetString());
        Assert.Equal(CatalogRules.ProtectedDelete, cat6.GetProperty("deleteBlockedReason").GetString());
        Assert.False(camera.GetProperty("protected").GetBoolean());
        Assert.Equal(CatalogRules.SeededDelete, camera.GetProperty("deleteBlockedReason").GetString());
        Assert.Equal("Threshold", drops.GetProperty("unitType").GetString());
        Assert.Equal(100m, drops.GetProperty("thresholdAmount").GetDecimal());
    }

    [DbFact]
    public async Task An_admin_who_is_not_a_superadmin_is_told_who_may_delete()
    {
        var made = await SeedItem(Site.Lan);
        var session = await SignedIn();

        var detail = await GetDetail(session, "lan", made.Id);

        Assert.False(detail.GetProperty("canDelete").GetBoolean());
        Assert.Contains("superadmin", detail.GetProperty("deleteBlockedReason").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [DbFact]
    public async Task A_deletable_item_has_no_reason()
    {
        var made = await SeedItem(Site.Lan);
        var session = await SignedInSuper();

        var detail = await GetDetail(session, "lan", made.Id);

        Assert.True(detail.GetProperty("canDelete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("deleteBlockedReason").ValueKind);
    }

    [DbTheory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("{00000000-0000-0000-0000-000000000001}")]
    [InlineData("0000000000000000000000000000000a")]
    public async Task An_id_that_is_not_a_hyphenated_guid_is_a_404_without_a_lookup(string id)
    {
        var session = await SignedIn();

        using var response = await session.Get($"{CatalogPath("lan")}/{Uri.EscapeDataString(id)}");

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_lan_id_on_the_car_route_is_a_404_and_the_other_way_round()
    {
        var lan = await SeedItem(Site.Lan);
        var car = await SeedItem(Site.Car);
        var session = await SignedInSuper();

        using var lanOnCar = await session.Get(ItemPath("car", lan.Id));
        using var carOnLan = await session.Get(ItemPath("lan", car.Id));
        using var okLan = await session.Get(ItemPath("lan", lan.Id));
        using var okCar = await session.Get(ItemPath("car", car.Id));

        await FormsHost.AssertProblem(lanOnCar, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(carOnLan, HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.OK, okLan.StatusCode);
        Assert.Equal(HttpStatusCode.OK, okCar.StatusCode);
    }

    private static List<string> Codes(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("code").GetString()!)];
}
