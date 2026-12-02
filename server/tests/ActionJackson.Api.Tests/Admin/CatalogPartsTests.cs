using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// The parts list (bill of materials) of an item: saved whole, never a loop, never another site's item.
[Collection(CatalogCollection.Name)]
public class CatalogPartsTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    private static JsonElement Components(JsonElement detail) => detail.GetProperty("components");

    [DbFact]
    public async Task A_parts_list_is_saved_whole_and_the_version_moves()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan, price: 1m);
        var b = await SeedItem(Site.Lan, price: 2m);

        using var response = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (b.Id, 3m), (a.Id, 0.5m));

        var detail = await Ok(response);
        // A parts list has no order of its own (the table keeps none): the answer lists the parts by code.
        var expected = new[] { (a.Code, 0.5m), (b.Code, 3m) }.OrderBy(part => part.Item1, StringComparer.Ordinal).ToList();
        Assert.Equal(expected, Components(detail).EnumerateArray().Select(part => (part.GetProperty("code").GetString()!, part.GetProperty("quantity").GetDecimal())));
        Assert.True(detail.GetProperty("updatedAt").GetDateTimeOffset() > parent.UpdatedAt);
        Assert.Equal(2, (await StoredParts(Site.Lan, parent.Id)).Count);
        var row = Assert.Single(await AuditFor(AuditActions.CatalogComponents, parent.Code));
        Assert.Equal(2, Data(row).GetProperty("count").GetInt32());
        Assert.Equal(parent.Code, Data(row).GetProperty("code").GetString());

        // The part says who uses it.
        var partDetail = await GetDetail(session, "lan", a.Id);
        Assert.Equal(parent.Code, partDetail.GetProperty("usedBy")[0].GetProperty("code").GetString());
    }

    [DbFact]
    public async Task A_new_list_replaces_the_old_one_and_an_empty_list_clears_it()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);
        var b = await SeedItem(Site.Lan);
        using var first = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (a.Id, 1m));
        var afterFirst = await Ok(first);

        using var second = await PutParts(session, "lan", parent.Id, afterFirst.GetProperty("updatedAt").GetDateTimeOffset(), (b.Id, 2m));
        var afterSecond = await Ok(second);
        using var third = await PutParts(session, "lan", parent.Id, afterSecond.GetProperty("updatedAt").GetDateTimeOffset());

        Assert.Equal([b.Code], Components(afterSecond).EnumerateArray().Select(part => part.GetProperty("code").GetString()));
        Assert.Empty(Components(await Ok(third)).EnumerateArray());
        Assert.Empty(await StoredParts(Site.Lan, parent.Id));
    }

    [DbFact]
    public async Task The_same_list_again_is_a_200_with_no_write_and_no_audit_row()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);
        await SeedPart(Site.Lan, parent.Id, a.Id, 2m);

        using var response = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (a.Id, 2m));

        Assert.Equal(parent.UpdatedAt, (await Ok(response)).GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Empty(await AuditFor(AuditActions.CatalogComponents, parent.Code));
    }

    [DbFact]
    public async Task An_item_cannot_be_a_part_of_itself_or_be_listed_twice()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);

        using var self = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (parent.Id, 1m));
        using var twice = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (a.Id, 1m), (a.Id, 2m));

        Assert.Equal(["components[0].componentId"], await ErrorKeys(self));
        Assert.Equal(["components[1].componentId"], await ErrorKeys(twice));
        Assert.Empty(await StoredParts(Site.Lan, parent.Id));
    }

    [DbFact]
    public async Task A_to_b_and_then_b_to_a_is_a_loop_and_a_400()
    {
        var session = await SignedIn();
        var a = await SeedItem(Site.Lan);
        var b = await SeedItem(Site.Lan);
        using var first = await PutParts(session, "lan", a.Id, a.UpdatedAt, (b.Id, 1m));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var loop = await PutParts(session, "lan", b.Id, b.UpdatedAt, (a.Id, 1m));

        Assert.Equal(["components[0].componentId"], await ErrorKeys(loop));
        Assert.Empty(await StoredParts(Site.Lan, b.Id));
    }

    [DbFact]
    public async Task A_loop_through_three_items_is_a_400()
    {
        var session = await SignedIn();
        var a = await SeedItem(Site.Lan);
        var b = await SeedItem(Site.Lan);
        var c = await SeedItem(Site.Lan);
        await SeedPart(Site.Lan, a.Id, b.Id);
        await SeedPart(Site.Lan, b.Id, c.Id);

        using var loop = await PutParts(session, "lan", c.Id, c.UpdatedAt, (a.Id, 1m));
        using var fine = await PutParts(session, "lan", a.Id, a.UpdatedAt, (b.Id, 1m), (c.Id, 1m));

        Assert.Equal(["components[0].componentId"], await ErrorKeys(loop));
        Assert.Equal(HttpStatusCode.OK, fine.StatusCode);
    }

    [DbFact]
    public async Task Two_saves_that_would_make_a_loop_between_them_let_one_through()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var a = await SeedItem(Site.Lan);
        var b = await SeedItem(Site.Lan);

        var calls = await Task.WhenAll(
            PutParts(first, "lan", a.Id, a.UpdatedAt, (b.Id, 1m)),
            PutParts(second, "lan", b.Id, b.UpdatedAt, (a.Id, 1m)));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], calls.Select(call => call.StatusCode).Order().ToArray());
        var written = (await StoredParts(Site.Lan, a.Id)).Count + (await StoredParts(Site.Lan, b.Id)).Count;
        Assert.Equal(1, written);
        foreach (var call in calls)
        {
            call.Dispose();
        }
    }

    [DbFact]
    public async Task Another_sites_item_is_refused_like_a_missing_one()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var car = await SeedItem(Site.Car);

        using var response = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (car.Id, 1m));
        using var missing = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (Guid.NewGuid(), 1m));

        Assert.Equal(["components[0].componentId"], await ErrorKeys(response));
        Assert.Equal(["components[0].componentId"], await ErrorKeys(missing));
        Assert.Empty(await StoredParts(Site.Lan, parent.Id));
    }

    [DbFact]
    public async Task Fifty_parts_are_saved_and_fifty_one_are_not()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var parts = new List<(Guid, decimal)>();
        for (var i = 0; i < 51; i++)
        {
            parts.Add(((await SeedItem(Site.Lan)).Id, 1m));
        }

        using var over = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, [.. parts]);
        using var fifty = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, [.. parts.Take(50)]);

        Assert.Equal(["components"], await ErrorKeys(over));
        Assert.Equal(50, Components(await Ok(fifty)).GetArrayLength());
    }

    [DbTheory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("10000")]
    public async Task A_quantity_outside_the_range_is_a_400_on_its_line(string text)
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);

        using var response = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (a.Id, decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(["components[0].quantity"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task The_edges_of_the_quantity_range_are_saved()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);
        var b = await SeedItem(Site.Lan);

        using var response = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (a.Id, 9999.99m), (b.Id, 0.01m));

        Assert.Equal([0.01m, 9999.99m], Components(await Ok(response)).EnumerateArray().Select(part => part.GetProperty("quantity").GetDecimal()).Order());
    }

    [DbFact]
    public async Task A_list_from_an_old_version_is_a_409_and_changes_nothing()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);
        var b = await SeedItem(Site.Lan);
        using var first = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (a.Id, 1m));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var stale = await PutParts(session, "lan", parent.Id, parent.UpdatedAt, (b.Id, 1m));

        Assert.Contains("reload", await DetailOf(stale, HttpStatusCode.Conflict), StringComparison.OrdinalIgnoreCase);
        Assert.Equal([a.Id], (await StoredParts(Site.Lan, parent.Id)).Select(part => part.Component));
    }

    [DbFact]
    public async Task Two_lists_from_one_version_leave_one_winner_and_a_409()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);
        var b = await SeedItem(Site.Lan);

        var calls = await Task.WhenAll(
            PutParts(first, "lan", parent.Id, parent.UpdatedAt, (a.Id, 1m)),
            PutParts(second, "lan", parent.Id, parent.UpdatedAt, (b.Id, 1m)));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], calls.Select(call => call.StatusCode).Order().ToArray());
        Assert.Single(await StoredParts(Site.Lan, parent.Id));
        foreach (var call in calls)
        {
            call.Dispose();
        }
    }

    [DbFact]
    public async Task A_list_for_an_item_that_is_gone_or_on_the_other_site_is_a_404()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);

        using var missing = await PutParts(session, "lan", Guid.NewGuid(), parent.UpdatedAt);
        using var wrongSite = await PutParts(session, "car", parent.Id, parent.UpdatedAt);

        await FormsHost.AssertProblem(missing, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(wrongSite, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_body_without_the_list_or_the_version_names_both()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);

        using var response = await session.Send(HttpMethod.Put, $"{ItemPath("lan", parent.Id)}/components", new JsonObject(), true);

        Assert.Equal(["components", "expectedUpdatedAt"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task A_protected_item_can_have_parts_and_be_a_part()
    {
        var session = await SignedIn();
        var cat6 = await IdOf(Site.Lan, "CAT6-RUN");
        var made = await SeedItem(Site.Lan);
        var version = VersionOf(await GetDetail(session, "lan", cat6));
        try
        {
            using var response = await PutParts(session, "lan", cat6, version, (made.Id, 2m));

            Assert.Equal(1, Components(await Ok(response)).GetArrayLength());
        }
        finally
        {
            await using var db = database.Lan();
            db.CatalogItemComponents.RemoveRange(db.CatalogItemComponents.Where(part => part.ParentId == cat6));
            await db.SaveChangesAsync();
        }
    }

    [DbFact]
    public async Task A_parts_save_without_the_antiforgery_token_writes_nothing()
    {
        var session = await SignedIn();
        var parent = await SeedItem(Site.Lan);
        var a = await SeedItem(Site.Lan);

        using var response = await session.Send(HttpMethod.Put, $"{ItemPath("lan", parent.Id)}/components", PartsBody(parent.UpdatedAt, (a.Id, 1m)), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await StoredParts(Site.Lan, parent.Id));
    }
}
