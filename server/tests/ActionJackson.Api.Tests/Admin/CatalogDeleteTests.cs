using System.Net;
using System.Text.Json.Nodes;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// Deleting an item: a superadmin only, and only an item the site was not seeded with and the public quote does not need.
[Collection(CatalogCollection.Name)]
public class CatalogDeleteTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    private async Task<bool> Exists(Site site, Guid id)
    {
        await using var db = Open(site);
        return await db.CatalogItems.AnyAsync(item => item.Id == id);
    }

    [DbFact]
    public async Task An_admin_who_is_not_a_superadmin_gets_a_403_and_the_item_stays()
    {
        var admin = await SignedIn();
        var made = await SeedItem(Site.Lan);

        using var response = await Delete(admin, "lan", made.Id, made.UpdatedAt);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(await Exists(Site.Lan, made.Id));
        Assert.Empty(await AuditFor(AuditActions.CatalogDelete, made.Code));
    }

    [DbFact]
    public async Task Signed_out_a_delete_is_a_401()
    {
        var made = await SeedItem(Site.Lan);

        using var response = await Delete(host.NewSession(), "lan", made.Id, made.UpdatedAt);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(await Exists(Site.Lan, made.Id));
    }

    [DbFact]
    public async Task A_superadmin_deletes_a_new_item_and_it_is_audited()
    {
        var super = await SignedInSuper();
        var made = await SeedItem(Site.Lan);

        using var response = await Delete(super, "lan", made.Id, made.UpdatedAt);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await Exists(Site.Lan, made.Id));
        var row = Assert.Single(await AuditFor(AuditActions.CatalogDelete, made.Code));
        Assert.Equal(made.Code, Data(row).GetProperty("code").GetString());
        Assert.Equal(AuditActions.CatalogEntity, row.EntityType);
        Assert.Equal(Site.Lan, row.Site);
        using var again = await super.Get(ItemPath("lan", made.Id));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [DbFact]
    public async Task A_superadmin_deletes_on_car_too_and_the_lan_item_of_that_id_is_a_404()
    {
        var super = await SignedInSuper();
        var lan = await SeedItem(Site.Lan);
        var car = await SeedItem(Site.Car);

        using var wrong = await Delete(super, "car", lan.Id, lan.UpdatedAt);
        using var right = await Delete(super, "car", car.Id, car.UpdatedAt);

        await FormsHost.AssertProblem(wrong, HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);
        Assert.True(await Exists(Site.Lan, lan.Id));
        Assert.False(await Exists(Site.Car, car.Id));
    }

    [DbFact]
    public async Task The_items_own_parts_go_with_it_and_the_parts_stay()
    {
        var super = await SignedInSuper();
        var parent = await SeedItem(Site.Lan);
        var part = await SeedItem(Site.Lan);
        await SeedPart(Site.Lan, parent.Id, part.Id, 3m);

        using var response = await Delete(super, "lan", parent.Id, parent.UpdatedAt);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await Exists(Site.Lan, parent.Id));
        Assert.True(await Exists(Site.Lan, part.Id));
        await using var db = database.Lan();
        Assert.False(await db.CatalogItemComponents.AnyAsync(row => row.ParentId == parent.Id));
    }

    [DbFact]
    public async Task Quote_and_invoice_lines_that_used_the_item_keep_their_text()
    {
        var super = await SignedInSuper();
        var made = await SeedItem(Site.Lan, price: 40m);
        var customer = new Customer { Name = "Catalog Delete", Email = $"{Guid.NewGuid():N}@example.com" };
        var quote = new Quote
        {
            QuoteNumber = ActionJackson.Data.UniqueNumber.RandomEightDigits(),
            CustomerId = customer.Id,
            Status = QuoteStatus.Pending,
            Kind = QuoteKinds.DropsOnly,
            Subtotal = 80m,
            Total = 80m,
            CreatedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero),
        };
        quote.Lines.Add(new QuoteLine { CatalogItemId = made.Id, Description = "Install a thing", Quantity = 2m, UnitPrice = 40m, LineTotal = 80m });
        await using (var db = database.Lan())
        {
            db.Customers.Add(customer);
            db.Quotes.Add(quote);
            await db.SaveChangesAsync();
        }

        using var response = await Delete(super, "lan", made.Id, made.UpdatedAt);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var read = database.Lan();
        var line = await read.QuoteLines.AsNoTracking().SingleAsync(l => l.QuoteId == quote.Id);
        Assert.Null(line.CatalogItemId);
        Assert.Equal("Install a thing", line.Description);
        Assert.Equal(80m, line.LineTotal);
    }

    [DbFact]
    public async Task An_item_that_is_a_part_of_another_is_a_409_naming_the_item_that_uses_it()
    {
        var super = await SignedInSuper();
        var parent = await SeedItem(Site.Lan);
        var part = await SeedItem(Site.Lan);
        await SeedPart(Site.Lan, parent.Id, part.Id);

        using var response = await Delete(super, "lan", part.Id, part.UpdatedAt);

        var detail = await DetailOf(response, HttpStatusCode.Conflict);
        Assert.Contains(parent.Code, detail, StringComparison.Ordinal);
        Assert.True(await Exists(Site.Lan, part.Id));
        Assert.Empty(await AuditFor(AuditActions.CatalogDelete, part.Code));
    }

    [DbTheory]
    [InlineData("CAT6-RUN")]
    [InlineData("DEPOSIT-WHOLE")]
    public async Task An_item_the_public_quote_needs_is_a_409_and_stays(string code)
    {
        var super = await SignedInSuper();
        var id = await IdOf(Site.Lan, code);
        var version = VersionOf(await GetDetail(super, "lan", id));

        using var response = await Delete(super, "lan", id, version);

        Assert.Equal(CatalogRules.ProtectedDelete, await DetailOf(response, HttpStatusCode.Conflict));
        Assert.True(await Exists(Site.Lan, id));
    }

    [DbFact]
    public async Task A_seeded_item_that_is_not_needed_is_a_409_that_says_to_turn_it_off()
    {
        var super = await SignedInSuper();
        var id = await IdOf(Site.Lan, "DOORBELL-INSTALL");
        var version = VersionOf(await GetDetail(super, "lan", id));

        using var response = await Delete(super, "lan", id, version);

        Assert.Equal(CatalogRules.SeededDelete, await DetailOf(response, HttpStatusCode.Conflict));
        Assert.True(await Exists(Site.Lan, id));
    }

    [DbFact]
    public async Task A_delete_from_an_old_version_is_a_409_and_the_item_stays()
    {
        var super = await SignedInSuper();
        var made = await SeedItem(Site.Lan);
        using var turnOff = await SetActive(super, "lan", made.Id, false, made.UpdatedAt);
        Assert.Equal(HttpStatusCode.OK, turnOff.StatusCode);

        using var response = await Delete(super, "lan", made.Id, made.UpdatedAt);

        Assert.Contains("reload", await DetailOf(response, HttpStatusCode.Conflict), StringComparison.OrdinalIgnoreCase);
        Assert.True(await Exists(Site.Lan, made.Id));
    }

    [DbFact]
    public async Task A_delete_of_an_item_that_is_not_there_is_a_404()
    {
        var super = await SignedInSuper();

        using var response = await Delete(super, "lan", Guid.NewGuid(), DateTimeOffset.UtcNow);

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_delete_without_a_version_is_a_400_and_without_the_token_is_refused()
    {
        var super = await SignedInSuper();
        var made = await SeedItem(Site.Lan);

        using var noVersion = await super.Send(HttpMethod.Delete, ItemPath("lan", made.Id), new JsonObject(), true);
        using var noToken = await Delete(super, "lan", made.Id, made.UpdatedAt, withToken: false);

        Assert.Equal(["expectedUpdatedAt"], await ErrorKeys(noVersion));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.True(await Exists(Site.Lan, made.Id));
    }

    // The two writers start together, 20 times on fresh items. A 500 is recorded in core.server_errors before the answer goes out,
    // and that table is shared across the collection, so only the rows of the lan catalog's paths are counted. The test reads the
    // type and the stack of any new one, not only the status.
    [DbFact]
    public async Task A_part_added_while_the_delete_waits_is_a_409_and_never_a_500()
    {
        var super = await SignedInSuper();
        var admin = await SignedIn();
        var before = await CatalogErrors();

        for (var round = 0; round < 20; round++)
        {
            var parent = await SeedItem(Site.Lan);
            var victim = await SeedItem(Site.Lan);

            var calls = await Task.WhenAll(
                Delete(super, "lan", victim.Id, victim.UpdatedAt),
                PutParts(admin, "lan", parent.Id, parent.UpdatedAt, (victim.Id, 1m)));

            // The delete went first (the list then names a part that is gone: a 400, or a 409 when the database refused the row),
            // or the list did (the delete is a 409 naming the item that uses it).
            var statuses = calls.Select(call => call.StatusCode).ToArray();
            foreach (var call in calls)
            {
                call.Dispose();
            }

            var recorded = await NewCatalogErrors(before);
            Assert.True(
                (statuses[0] == HttpStatusCode.NoContent && statuses[1] is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
                || (statuses[0] == HttpStatusCode.Conflict && statuses[1] == HttpStatusCode.OK),
                $"round {round}: {string.Join(", ", statuses)}\n{recorded}");
            Assert.True(recorded.Length == 0, $"round {round}: a server error was recorded\n{recorded}");
        }
    }

    // The delete takes the site's parts lock, the one a save of a parts list holds: with it held elsewhere the lan delete waits
    // and only then goes through, while the car's delete (the key is per schema) never waits.
    [DbFact]
    public async Task A_delete_waits_for_the_sites_parts_lock_and_the_other_site_does_not()
    {
        var super = await SignedInSuper();
        var lan = await SeedItem(Site.Lan);
        var car = await SeedItem(Site.Car);

        await using var holder = Open(Site.Lan);
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('lan:catalog-parts', 0))");

        var lanDelete = Delete(super, "lan", lan.Id, lan.UpdatedAt);
        using var carDelete = await Delete(super, "car", car.Id, car.UpdatedAt);
        await Task.Delay(500);

        Assert.Equal(HttpStatusCode.NoContent, carDelete.StatusCode);
        Assert.False(lanDelete.IsCompleted, "the lan delete did not wait for the parts lock");

        await transaction.CommitAsync();
        using var done = await lanDelete.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.False(await Exists(Site.Lan, lan.Id));
    }

    // The backstop, for a part row made by a path that does not take the parts lock: it is written, not yet committed, after the
    // delete's used-by checks, and the delete's own statement waits for it, then the database refuses the item (23001, restrict:
    // the keys are ON DELETE RESTRICT). That is a 409 with the backstop's sentence, never a 500.
    [DbFact]
    public async Task A_part_row_committed_while_the_delete_runs_is_a_409_even_without_the_lock()
    {
        var super = await SignedInSuper();
        var parent = await SeedItem(Site.Lan);
        var victim = await SeedItem(Site.Lan);
        var before = await CatalogErrors();

        await using var writer = Open(Site.Lan);
        await using var transaction = await writer.Database.BeginTransactionAsync();
        writer.CatalogItemComponents.Add(new CatalogItemComponent { ParentId = parent.Id, ComponentId = victim.Id, Quantity = 1m });
        await writer.SaveChangesAsync();

        var delete = Delete(super, "lan", victim.Id, victim.UpdatedAt);
        await Task.Delay(1000);
        Assert.False(delete.IsCompleted, "the delete did not wait for the part row");
        await transaction.CommitAsync();

        using var response = await delete.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("Another item just took this one as a part. Reload the page.", await DetailOf(response, HttpStatusCode.Conflict));
        Assert.True(await Exists(Site.Lan, victim.Id));
        Assert.Equal(before.Count, (await CatalogErrors()).Count);
    }

    // How many server errors the lan catalog's routes have recorded so far, and the latest time. An error that comes again is an
    // upsert that raises its count, so the count, not the rows, is what grows.
    private async Task<(long Count, long LastSeenTicks)> CatalogErrors()
    {
        await using var core = database.Core();
        var rows = await core.ServerErrors.AsNoTracking().Where(error => error.Path.StartsWith("/api/admin/lan/catalog/")).ToListAsync();
        return (rows.Sum(error => (long)error.Count), rows.Select(error => error.LastSeen.UtcTicks).DefaultIfEmpty(0).Max());
    }

    private async Task<string> NewCatalogErrors((long Count, long LastSeenTicks) before)
    {
        if ((await CatalogErrors()).Count == before.Count)
        {
            return "";
        }

        await using var core = database.Core();
        var rows = await core.ServerErrors.AsNoTracking().Where(error => error.Path.StartsWith("/api/admin/lan/catalog/")).ToListAsync();
        var text = string.Join(
            "\n",
            rows.Where(error => error.LastSeen.UtcTicks > before.LastSeenTicks)
                .Select(error => $"{error.Path}: {error.Type}: {error.Message}\n{error.Stack}"));
        return text.Length == 0 ? "(the count rose, no row is newer)" : text;
    }
}
