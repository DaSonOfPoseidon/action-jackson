using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The quote builder against settings and catalog rows that these tests change: the labor rate and the deposit
// items. The tests of QuoteAdminTests read the seeded values, so a test that changes them lives in a class (and so a
// database) of its own, and puts them back.
public class QuoteAdminEnvironmentTests(SharedAdminHost shared) : IClassFixture<SharedAdminHost>
{
    private static readonly DateTimeOffset Base = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private TestDatabase database => shared.Database;

    private AdminHost host => shared.Host!;

    private async Task<AdminSession> SignedIn()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var response = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return session;
    }

    private async Task<string> Seed(string kind = QuoteKinds.DropsOnly)
    {
        await using var db = database.Lan();
        var customer = new Customer { Name = "Env Customer", Email = $"{Guid.NewGuid():N}@example.com" };
        var quote = new Quote
        {
            QuoteNumber = UniqueNumber.RandomEightDigits(),
            CustomerId = customer.Id,
            Status = QuoteStatus.Pending,
            Kind = kind,
            CreatedAt = Base,
            UpdatedAt = Base,
        };
        db.Customers.Add(customer);
        db.Quotes.Add(quote);
        await db.SaveChangesAsync();
        return quote.QuoteNumber;
    }

    private async Task SetRate(string json, Site site = Site.Lan)
    {
        await using var core = database.Core();
        await core.Settings.Where(s => s.Site == site).ExecuteUpdateAsync(set => set.SetProperty(s => s.Data, json));
    }

    private async Task<Guid> CatalogId(string code)
    {
        await using var db = database.Lan();
        return await db.CatalogItems.Where(item => item.Code == code).Select(item => item.Id).SingleAsync();
    }

    private static string Path(string number) => $"/api/admin/lan/quotes/{number}";

    private static JsonObject Save(params JsonNode[] lines) => new()
    {
        ["expectedStatus"] = "Pending",
        ["expectedUpdatedAt"] = Base.ToString("O"),
        ["discountPercent"] = 0m,
        ["lines"] = new JsonArray(lines),
    };

    private static JsonObject Labor(decimal hours) =>
        new() { ["labor"] = new JsonObject { ["description"] = "Survey", ["hours"] = hours } };

    private static JsonObject Cat(Guid id, decimal quantity) => new() { ["catalogItemId"] = id.ToString(), ["quantity"] = quantity };

    [DbFact]
    public async Task Labor_is_hours_times_the_sites_rate_rounded_once_away_from_zero()
    {
        var session = await SignedIn();
        var number = await Seed();
        await SetRate("""{"laborRate": 47.33}""");
        try
        {
            // 1.25 h x 47.33 = 59.1625, which is 59.16.
            using var response = await session.Send(HttpMethod.Put, $"{Path(number)}/lines", Save(Labor(1.25m)), true);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await AdminSession.Json(response);
            var line = body.GetProperty("lines")[0];
            Assert.Equal(59.16m, line.GetProperty("lineTotal").GetDecimal());
            Assert.Equal(47.33m, line.GetProperty("unitPrice").GetDecimal());
            Assert.Equal(1.25m, line.GetProperty("laborHours").GetDecimal());
            Assert.Equal(59.16m, body.GetProperty("total").GetDecimal());
        }
        finally
        {
            await SetRate("""{"laborRate": 50}""");
        }
    }

    [DbFact]
    public async Task A_car_quote_is_priced_at_car_rate_and_without_a_car_rate_a_labor_line_is_the_same_400()
    {
        var session = await SignedIn();
        await using (var db = database.Car())
        {
            var customer = new Customer { Name = "Env Car", Email = $"{Guid.NewGuid():N}@example.com" };
            db.Customers.Add(customer);
            db.Quotes.Add(new Quote
            {
                QuoteNumber = "88880001",
                CustomerId = customer.Id,
                Status = QuoteStatus.Pending,
                Kind = QuoteKinds.CarInstall,
                CreatedAt = Base,
                UpdatedAt = Base,
            });
            await db.SaveChangesAsync();
        }

        var carPath = "/api/admin/car/quotes/88880001";
        await SetRate("""{"laborRate": 62.5}""", Site.Car);
        try
        {
            using var priced = await session.Send(HttpMethod.Post, $"{carPath}/calculate", Save(Labor(2m)), true);
            Assert.Equal(125m, (await AdminSession.Json(priced)).GetProperty("total").GetDecimal());

            await SetRate("""{}""", Site.Car);
            using var refused = await session.Send(HttpMethod.Post, $"{carPath}/calculate", Save(Labor(2m)), true);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var errors = (await AdminSession.Json(refused)).GetProperty("errors");
            Assert.Equal("The labor rate is not set.", errors.GetProperty("lines[0].labor")[0].GetString());
        }
        finally
        {
            await SetRate("""{"laborRate": 50}""", Site.Car);
        }
    }

    [DbTheory]
    [InlineData("""{}""")]
    [InlineData("""{"laborRate": "abc"}""")]
    [InlineData("""{"laborRate": "50"}""")]
    [InlineData("""{"laborRate": 0}""")]
    [InlineData("""{"laborRate": -5}""")]
    [InlineData("""{"laborRate": 47.333}""")]
    [InlineData("""{"laborRate": null}""")]
    public async Task Without_a_usable_labor_rate_a_labor_line_is_a_400_and_catalog_lines_still_save(string setting)
    {
        var session = await SignedIn();
        var number = await Seed();
        var camera = await CatalogId("CAMERA-INSTALL");
        await SetRate(setting);
        try
        {
            using var builder = await session.Get("/api/admin/lan/quotes/builder");
            using var labor = await session.Send(HttpMethod.Put, $"{Path(number)}/lines", Save(Cat(camera, 1m), Labor(1m)), true);
            using var calculation = await session.Send(HttpMethod.Post, $"{Path(number)}/calculate", Save(Labor(1m)), true);
            using var catalogOnly = await session.Send(HttpMethod.Put, $"{Path(number)}/lines", Save(Cat(camera, 1m)), true);

            Assert.Equal(JsonValueKind.Null, (await AdminSession.Json(builder)).GetProperty("laborRate").ValueKind);
            foreach (var response in new[] { labor, calculation })
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                var errors = (await AdminSession.Json(response)).GetProperty("errors");
                Assert.Equal(["The labor rate is not set."], errors.EnumerateObject().Single(p => p.Name.EndsWith(".labor", StringComparison.Ordinal)).Value.EnumerateArray().Select(m => m.GetString()));
            }

            Assert.Equal(HttpStatusCode.OK, catalogOnly.StatusCode);
            Assert.Equal(150m, (await AdminSession.Json(catalogOnly)).GetProperty("total").GetDecimal());
        }
        finally
        {
            await SetRate("""{"laborRate": 50}""");
        }
    }

    [DbFact]
    public async Task A_missing_whole_home_deposit_item_is_a_503_and_never_a_zero_deposit()
    {
        var session = await SignedIn();
        var number = await Seed(QuoteKinds.WholeHome);
        var camera = await CatalogId("CAMERA-INSTALL");
        await using (var db = database.Lan())
        {
            await db.CatalogItems.Where(i => i.Code == "DEPOSIT-WHOLE").ExecuteUpdateAsync(set => set.SetProperty(i => i.IsActive, false));
        }

        try
        {
            using var calculation = await session.Send(HttpMethod.Post, $"{Path(number)}/calculate", Save(Cat(camera, 1m)), true);
            using var save = await session.Send(HttpMethod.Put, $"{Path(number)}/lines", Save(Cat(camera, 1m)), true);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, calculation.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, save.StatusCode);
            await using var read = database.Lan();
            Assert.Empty(await read.QuoteLines.Where(l => read.Quotes.Any(q => q.Id == l.QuoteId && q.QuoteNumber == number)).ToListAsync());
        }
        finally
        {
            await using var db = database.Lan();
            await db.CatalogItems.Where(i => i.Code == "DEPOSIT-WHOLE").ExecuteUpdateAsync(set => set.SetProperty(i => i.IsActive, true));
        }
    }

    [DbFact]
    public async Task A_missing_drops_deposit_item_is_a_503_for_a_drops_quote_only()
    {
        var session = await SignedIn();
        var drops = await Seed();
        var whole = await Seed(QuoteKinds.WholeHome);
        var camera = await CatalogId("CAMERA-INSTALL");
        await using (var db = database.Lan())
        {
            await db.CatalogItems.Where(i => i.Code == "DEPOSIT-DROPS").ExecuteUpdateAsync(set => set.SetProperty(i => i.IsActive, false));
        }

        try
        {
            using var dropsResponse = await session.Send(HttpMethod.Post, $"{Path(drops)}/calculate", Save(Cat(camera, 1m)), true);
            using var wholeResponse = await session.Send(HttpMethod.Post, $"{Path(whole)}/calculate", Save(Cat(camera, 1m)), true);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, dropsResponse.StatusCode);
            Assert.Equal(HttpStatusCode.OK, wholeResponse.StatusCode);
        }
        finally
        {
            await using var db = database.Lan();
            await db.CatalogItems.Where(i => i.Code == "DEPOSIT-DROPS").ExecuteUpdateAsync(set => set.SetProperty(i => i.IsActive, true));
        }
    }
}
