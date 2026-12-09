using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Business;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Business;

// The car quote's instant price: POST /api/car/quotes/calculate, and the same price stored by POST /api/car/quotes. Each test
// lists a vehicle of its own (a make and model nothing else uses) in the shared database, and sets the labor rate it needs.
public class CarVehiclePriceEndpointTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string CalculatePath = "/api/car/quotes/calculate";
    private const string QuotePath = "/api/car/quotes";

    private readonly FormsHost host = new(database);

    public void Dispose() => host.Dispose();

    private static JsonObject Calculate(string make, string model, int year = 2020, string[]? services = null, string equipment = "we-supply") =>
        new()
        {
            ["vehicle"] = new JsonObject { ["year"] = year, ["make"] = make, ["model"] = model, ["trim"] = "Sport" },
            ["services"] = new JsonArray([.. (services ?? ["car-audio"]).Select(service => (JsonNode?)service)]),
            ["equipment"] = equipment,
        };

    private static JsonObject Quote(string make, string model, int year = 2020, string[]? services = null, string equipment = "we-supply", string? email = null)
    {
        var body = CarForms.Quote(email);
        var request = Calculate(make, model, year, services, equipment);
        body["vehicle"] = request["vehicle"]!.DeepClone();
        body["services"] = request["services"]!.DeepClone();
        body["equipment"] = equipment;
        return body;
    }

    private async Task<JsonElement> CalculateOk(JsonObject body)
    {
        using var response = await host.Post(CalculatePath, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FormsHost.Json(response);
    }

    private static void AssertNotPriced(JsonElement answer)
    {
        Assert.False(answer.GetProperty("priced").GetBoolean());
        Assert.Equal(0, answer.GetProperty("lines").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("subtotal").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("total").ValueKind);
        Assert.Equal(0m, answer.GetProperty("deposit").GetDecimal());
    }

    [DbFact]
    public async Task A_listed_vehicle_is_priced_with_its_parts_and_labor_and_no_deposit()
    {
        await VehiclePriceRows.SetRateAsync(database, 50m);
        var make = VehiclePriceRows.Name("Honda");
        var head = await VehiclePriceRows.ItemAsync(database, 199.99m);
        var harness = await VehiclePriceRows.ItemAsync(database, 12.5m);
        await VehiclePriceRows.PriceAsync(database, make, "Civic", hours: 2.5m, parts: [(head, 1m), (harness, 2m)]);

        var answer = await CalculateOk(Calculate(make, "Civic"));

        Assert.True(answer.GetProperty("priced").GetBoolean());
        var lines = answer.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(3, lines.Count);

        // Parts by catalog code, then the labor line. No id and no code leaves the API.
        var parts = new[] { head, harness }.OrderBy(item => item.Code, StringComparer.Ordinal).ToList();
        Assert.Equal(parts[0].Price * (parts[0] == harness ? 2m : 1m), lines[0].GetProperty("lineTotal").GetDecimal());
        Assert.Equal("Labor: Car audio", lines[2].GetProperty("description").GetString());
        Assert.Equal(2.5m, lines[2].GetProperty("quantity").GetDecimal());
        Assert.Equal(50m, lines[2].GetProperty("unitPrice").GetDecimal());
        Assert.Equal(125m, lines[2].GetProperty("lineTotal").GetDecimal());
        Assert.Equal(349.99m, answer.GetProperty("subtotal").GetDecimal());
        Assert.Equal(349.99m, answer.GetProperty("total").GetDecimal());
        Assert.Equal(0m, answer.GetProperty("deposit").GetDecimal());
        Assert.DoesNotContain("catalogItemId", answer.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"id\"", answer.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [DbFact]
    public async Task The_make_and_model_match_by_their_keys_and_the_year_range_is_inclusive()
    {
        var make = VehiclePriceRows.Name("Mercedes-Benz");
        var item = await VehiclePriceRows.ItemAsync(database, 10m);
        await VehiclePriceRows.PriceAsync(database, make, "C 300", from: 2018, to: 2022, parts: [(item, 1m)]);
        var spelled = make.ToUpperInvariant().Replace("-", " ", StringComparison.Ordinal);

        Assert.True((await CalculateOk(Calculate(spelled, "c-300", year: 2018))).GetProperty("priced").GetBoolean());
        Assert.True((await CalculateOk(Calculate(make, "C300", year: 2022))).GetProperty("priced").GetBoolean());
        AssertNotPriced(await CalculateOk(Calculate(make, "C300", year: 2017)));
        AssertNotPriced(await CalculateOk(Calculate(make, "C300", year: 2023)));
    }

    [DbFact]
    public async Task A_vehicle_that_is_not_listed_is_a_request_with_no_amounts()
    {
        AssertNotPriced(await CalculateOk(Calculate(VehiclePriceRows.Name("Nobody"), "Nothing")));
    }

    [DbFact]
    public async Task One_service_with_no_entry_makes_the_whole_quote_a_request_never_a_partial_price()
    {
        var make = VehiclePriceRows.Name("Subaru");
        var item = await VehiclePriceRows.ItemAsync(database, 10m);
        await VehiclePriceRows.PriceAsync(database, make, "Outback", parts: [(item, 1m)]);

        AssertNotPriced(await CalculateOk(Calculate(make, "Outback", services: ["car-audio", "remote-start"])));
        Assert.True((await CalculateOk(Calculate(make, "Outback", services: ["car-audio"]))).GetProperty("priced").GetBoolean());
    }

    [DbTheory]
    [InlineData("customer-supplies")]
    [InlineData("not-sure")]
    public async Task Only_we_supply_is_priced_from_the_list(string equipment)
    {
        var make = VehiclePriceRows.Name("Toyota");
        var item = await VehiclePriceRows.ItemAsync(database, 10m);
        await VehiclePriceRows.PriceAsync(database, make, "Camry", parts: [(item, 1m)]);

        AssertNotPriced(await CalculateOk(Calculate(make, "Camry", equipment: equipment)));
    }

    [DbFact]
    public async Task An_inactive_entry_or_an_inactive_part_is_a_request()
    {
        var off = VehiclePriceRows.Name("Mazda");
        var item = await VehiclePriceRows.ItemAsync(database, 10m);
        await VehiclePriceRows.PriceAsync(database, off, "Three", active: false, parts: [(item, 1m)]);
        var offPart = VehiclePriceRows.Name("Kia");
        var dead = await VehiclePriceRows.ItemAsync(database, 10m, active: false);
        await VehiclePriceRows.PriceAsync(database, offPart, "Soul", parts: [(dead, 1m)]);

        AssertNotPriced(await CalculateOk(Calculate(off, "Three")));
        AssertNotPriced(await CalculateOk(Calculate(offPart, "Soul")));
    }

    [DbFact]
    public async Task Labor_hours_with_no_labor_rate_are_a_request_and_parts_alone_need_no_rate()
    {
        var withLabor = VehiclePriceRows.Name("Ford");
        var partsOnly = VehiclePriceRows.Name("Dodge");
        var item = await VehiclePriceRows.ItemAsync(database, 10m);
        await VehiclePriceRows.PriceAsync(database, withLabor, "Focus", hours: 1m, parts: [(item, 1m)]);
        await VehiclePriceRows.PriceAsync(database, partsOnly, "Ram", parts: [(item, 1m)]);

        await VehiclePriceRows.SetRateAsync(database, null);
        AssertNotPriced(await CalculateOk(Calculate(withLabor, "Focus")));
        Assert.True((await CalculateOk(Calculate(partsOnly, "Ram"))).GetProperty("priced").GetBoolean());

        await VehiclePriceRows.SetRateAsync(database, 40m);
        var priced = await CalculateOk(Calculate(withLabor, "Focus"));
        Assert.Equal(50m, priced.GetProperty("total").GetDecimal());
    }

    [DbFact]
    public async Task Another_sites_list_is_never_read()
    {
        var make = VehiclePriceRows.Name("Lancia");
        var item = await VehiclePriceRows.ItemAsync(database, 10m, lan: true);
        await VehiclePriceRows.PriceAsync(database, make, "Delta", lan: true, parts: [(item, 1m)]);

        AssertNotPriced(await CalculateOk(Calculate(make, "Delta")));
    }

    [DbFact]
    public async Task A_calculate_body_is_checked_by_json_path_and_needs_no_customer()
    {
        var body = Calculate("", "Civic", year: 1949, services: ["car-audio", "car-audio"], equipment: "maybe");

        using var response = await host.Post(CalculatePath, body);

        var errors = (await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("vehicle.year", out _));
        Assert.True(errors.TryGetProperty("vehicle.make", out _));
        Assert.True(errors.TryGetProperty("services[1]", out _));
        Assert.True(errors.TryGetProperty("equipment", out _));
        Assert.False(errors.TryGetProperty("customer.email", out _));

        using var empty = await host.Post(CalculatePath, JsonNode.Parse("{}"));
        await FormsHost.AssertProblem(empty, HttpStatusCode.BadRequest);
    }

    [DbFact]
    public async Task A_calculate_writes_nothing()
    {
        var make = VehiclePriceRows.Name("Nissan");
        var item = await VehiclePriceRows.ItemAsync(database, 10m);
        await VehiclePriceRows.PriceAsync(database, make, "Leaf", parts: [(item, 1m)]);
        await using var car = database.Car();
        var quotes = await car.Quotes.CountAsync();
        await using var core = database.Core();
        var mail = await core.EmailOutbox.CountAsync();

        await CalculateOk(Calculate(make, "Leaf"));

        Assert.Equal(quotes, await car.Quotes.CountAsync());
        Assert.Equal(mail, await core.EmailOutbox.CountAsync());
    }

    [DbFact]
    public async Task A_listed_vehicles_quote_is_stored_priced_pending_with_its_lines_and_the_same_amounts_as_the_calculation()
    {
        await VehiclePriceRows.SetRateAsync(database, 50m);
        var make = VehiclePriceRows.Name("Honda");
        var head = await VehiclePriceRows.ItemAsync(database, 199.99m);
        var harness = await VehiclePriceRows.ItemAsync(database, 12.5m);
        await VehiclePriceRows.PriceAsync(database, make, "Accord", hours: 2.5m, parts: [(head, 1m), (harness, 2m)]);
        var email = Forms.NewEmail();
        var calculated = await CalculateOk(Calculate(make, "Accord"));

        using var response = await host.Post(QuotePath, Quote(make, "Accord", email: email));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await FormsHost.Json(response);
        Assert.True(body.GetProperty("priced").GetBoolean());
        Assert.Equal(calculated.GetProperty("subtotal").GetDecimal(), body.GetProperty("subtotal").GetDecimal());
        Assert.Equal(calculated.GetProperty("total").GetDecimal(), body.GetProperty("total").GetDecimal());
        Assert.Equal(0m, body.GetProperty("deposit").GetDecimal());
        Assert.Equal(6, body.EnumerateObject().Count());

        var number = body.GetProperty("quoteNumber").GetString()!;
        await using var car = database.Car();
        var quote = await car.Quotes.Include(q => q.Lines).SingleAsync(q => q.QuoteNumber == number);
        Assert.Equal(QuoteStatus.Pending, quote.Status);
        Assert.Equal(QuoteKinds.CarInstall, quote.Kind);
        Assert.Equal((0m, 349.99m, 349.99m, 0m), (quote.DiscountPercent, quote.Subtotal, quote.Total, quote.Deposit));

        var stored = quote.Lines.OrderBy(line => line.SortOrder).ToList();
        var shown = calculated.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(shown.Count, stored.Count);
        for (var i = 0; i < stored.Count; i++)
        {
            Assert.Equal(i, stored[i].SortOrder);
            Assert.Equal(shown[i].GetProperty("description").GetString(), stored[i].Description);
            Assert.Equal(shown[i].GetProperty("quantity").GetDecimal(), stored[i].Quantity);
            Assert.Equal(shown[i].GetProperty("unitPrice").GetDecimal(), stored[i].UnitPrice);
            Assert.Equal(shown[i].GetProperty("lineTotal").GetDecimal(), stored[i].LineTotal);
        }

        Assert.All(stored.Take(2), line =>
        {
            Assert.False(line.IsLabor);
            Assert.NotNull(line.CatalogItemId);
            Assert.Null(line.LaborHours);
        });
        var labor = stored[2];
        Assert.True(labor.IsLabor);
        Assert.Null(labor.CatalogItemId);
        Assert.Equal(2.5m, labor.LaborHours);

        // The sum of the stored lines is the stored subtotal (the builder's own rule).
        Assert.Equal(quote.Subtotal, stored.Sum(line => line.LineTotal));

        await using var core = database.Core();
        var mail = await core.EmailOutbox.Where(m => m.Subject.Contains(number)).ToListAsync();
        var admin = Assert.Single(mail);
        Assert.Contains("Priced from the vehicle price list", admin.TextBody);
        Assert.Contains("349.99", admin.TextBody);
        Assert.DoesNotContain("Deposit Required", admin.TextBody);
    }

    [DbFact]
    public async Task A_quote_for_a_vehicle_that_is_not_listed_stays_a_request_with_no_lines()
    {
        var make = VehiclePriceRows.Name("Nobody");

        using var response = await host.Post(QuotePath, Quote(make, "Nothing"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await FormsHost.Json(response);
        Assert.False(body.GetProperty("priced").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("total").ValueKind);
        var number = body.GetProperty("quoteNumber").GetString()!;
        await using var car = database.Car();
        var quote = await car.Quotes.Include(q => q.Lines).SingleAsync(q => q.QuoteNumber == number);
        Assert.Empty(quote.Lines);
        Assert.Equal((0m, 0m, 0m), (quote.Subtotal, quote.Total, quote.Deposit));
    }

    [DbFact]
    public async Task A_quote_of_a_listed_vehicle_where_the_customer_supplies_the_parts_is_a_request()
    {
        var make = VehiclePriceRows.Name("Audi");
        var item = await VehiclePriceRows.ItemAsync(database, 10m);
        await VehiclePriceRows.PriceAsync(database, make, "A4", parts: [(item, 1m)]);

        using var response = await host.Post(QuotePath, Quote(make, "A4", equipment: "customer-supplies"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await FormsHost.Json(response);
        Assert.False(body.GetProperty("priced").GetBoolean());
        var number = body.GetProperty("quoteNumber").GetString()!;
        await using var car = database.Car();
        Assert.Empty((await car.Quotes.Include(q => q.Lines).SingleAsync(q => q.QuoteNumber == number)).Lines);
    }

    [DbFact]
    public async Task The_price_is_the_one_of_the_data_when_the_quote_is_made()
    {
        var make = VehiclePriceRows.Name("Volvo");
        var item = await VehiclePriceRows.ItemAsync(database, 100m);
        await VehiclePriceRows.PriceAsync(database, make, "V60", parts: [(item, 1m)]);
        Assert.Equal(100m, (await CalculateOk(Calculate(make, "V60"))).GetProperty("total").GetDecimal());

        await using (var car = database.Car())
        {
            await car.CatalogItems.Where(row => row.Id == item.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Price, 120m));
        }

        using var response = await host.Post(QuotePath, Quote(make, "V60"));
        var body = await FormsHost.Json(response);

        Assert.Equal(120m, body.GetProperty("total").GetDecimal());
    }

    [DbFact]
    public async Task The_labor_rate_is_read_through_the_same_snapshot_as_the_entries()
    {
        await VehiclePriceRows.SetRateAsync(database, 50m);
        try
        {
            await using var car = database.Car();
            var read = await ReadSnapshot.ExecuteAsync(
                car,
                async token =>
                {
                    var before = await CarPricing.LaborRateAsync(car, Site.Car, token);

                    // Another connection changes the rate: this snapshot must not see it.
                    await VehiclePriceRows.SetRateAsync(database, 75m);
                    var during = await CarPricing.LaborRateAsync(car, Site.Car, token);
                    return (before, during);
                },
                CancellationToken.None);

            Assert.Equal(50m, read.before);
            Assert.Equal(50m, read.during);
            await using var again = database.Car();
            Assert.Equal(75m, await CarPricing.LaborRateAsync(again, Site.Car, CancellationToken.None));
        }
        finally
        {
            await VehiclePriceRows.SetRateAsync(database, null);
        }
    }

    [DbFact]
    public async Task A_missing_or_unusable_rate_is_null()
    {
        await VehiclePriceRows.SetRateAsync(database, null);
        await using var car = database.Car();

        Assert.Null(await CarPricing.LaborRateAsync(car, Site.Car, CancellationToken.None));
    }
}
