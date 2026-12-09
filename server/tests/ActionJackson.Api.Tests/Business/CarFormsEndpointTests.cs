using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Business;

// The car site's consultation request and quote request: /api/car/*, written only to the car schema.
public class CarFormsEndpointTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string ConsultationPath = "/api/car/consultations";
    private const string QuotePath = "/api/car/quotes";

    private readonly FormsHost host = new(database);

    public void Dispose() => host.Dispose();

    [DbFact]
    public async Task A_consultation_is_saved_in_the_car_schema_with_its_vehicle_and_answers_201_with_only_its_number()
    {
        var email = Forms.NewEmail().ToUpperInvariant();
        var client = FormsHost.NewClient();

        using var response = await host.Post(ConsultationPath, CarForms.Consultation(email), client, userAgent: new string('u', 300));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await FormsHost.Json(response);
        var number = body.GetProperty("requestNumber").GetString()!;
        Assert.Matches("^[0-9]{8}$", number);
        Assert.Single(body.EnumerateObject());

        await using var car = database.Car();
        var row = await car.ConsultationRequests.SingleAsync(r => r.RequestNumber == number);
        Assert.Equal(email.ToLowerInvariant(), row.Email);
        Assert.Equal("Jane O'Neil", row.Name);
        Assert.Equal(ConsultationStatus.New, row.Status);
        Assert.Equal(client, row.SourceIp);
        Assert.Equal(200, row.UserAgent.Length);
        Assert.Equal(host.Time.GetUtcNow(), row.CreatedAt);
        var details = JsonNode.Parse(row.Details)!;
        Assert.Equal(2019, (int?)details["vehicle"]!["year"]);
        Assert.Equal("Ford", (string?)details["vehicle"]!["make"]);
        Assert.Equal("F-150", (string?)details["vehicle"]!["model"]);
        Assert.Equal("XLT", (string?)details["vehicle"]!["trim"]);
        Assert.Equal(["car-audio", "remote-start"], details["interestedServices"]!.AsArray().Select(n => (string?)n));
        Assert.Equal("Two subs in the back seat", (string?)details["message"]);
        Assert.Null(details["squareFootage"]);
    }

    [DbFact]
    public async Task A_consultation_is_never_written_to_the_lan_schema_and_the_site_is_the_routes()
    {
        var email = Forms.NewEmail();
        var body = CarForms.Consultation(email);
        body["site"] = "lan";
        var request = new HttpRequestMessage(HttpMethod.Post, ConsultationPath)
        {
            Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Host = "lan.actionjacksoninstalls.com";
        request.Headers.TryAddWithoutValidation("X-Site", "lan");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await using var lan = database.Lan();
        await using var car = database.Car();
        Assert.True(await car.ConsultationRequests.AnyAsync(r => r.Email == email));
        Assert.False(await lan.ConsultationRequests.AnyAsync(r => r.Email == email));
    }

    [DbFact]
    public async Task A_consultation_queues_an_admin_notice_with_the_car_subject_and_vehicle_and_an_acknowledgement()
    {
        var email = Forms.NewEmail();

        using var response = await host.Post(ConsultationPath, CarForms.Consultation(email));
        var number = (await FormsHost.Json(response)).GetProperty("requestNumber").GetString()!;

        await using var core = database.Core();
        var rows = await core.EmailOutbox.Where(m => m.Subject.Contains(number)).ToListAsync();
        Assert.Equal(2, rows.Count);
        var admin = Assert.Single(rows, m => m.Template == "consultation-admin");
        var ack = Assert.Single(rows, m => m.Template == "consultation-ack");
        Assert.StartsWith("[car] ", admin.Subject);
        Assert.Equal(FormsHost.AdminAddress, admin.ToAddress);
        Assert.Equal(email, ack.ToAddress);
        Assert.Contains("2019 Ford F-150 XLT", admin.TextBody);
        Assert.Contains("Car audio, Remote start", admin.TextBody);
        Assert.Contains("Two subs in the back seat", admin.TextBody);
        Assert.DoesNotContain("Square Footage", admin.TextBody);
        Assert.Contains("We'll review your request and contact you to schedule your consultation.", ack.TextBody);
        Assert.All(rows, m => Assert.Equal(EmailStatus.Pending, m.Status));
    }

    [DbFact]
    public async Task A_consultation_of_the_lan_shape_is_refused_with_the_car_fields_named()
    {
        using var response = await host.Post(ConsultationPath, Forms.Consultation());

        var errors = (await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("vehicle.year", out _));
        Assert.True(errors.TryGetProperty("vehicle.make", out _));
        Assert.True(errors.TryGetProperty("interestedServices[0]", out _));
        Assert.False(errors.TryGetProperty("property.squareFootage", out _));
    }

    [DbFact]
    public async Task Errors_are_keyed_by_json_path_and_nothing_is_saved()
    {
        var email = Forms.NewEmail();
        var body = CarForms.Consultation(email);
        body["vehicle"]!["year"] = 1949;
        body["vehicle"]!["make"] = new string('m', 41);
        body["interestedServices"] = new JsonArray("car-audio", "car-audio");
        await using var core = database.Core();
        var outboxBefore = await core.EmailOutbox.CountAsync();

        using var response = await host.Post(ConsultationPath, body);

        var errors = (await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("vehicle.year", out _));
        Assert.True(errors.TryGetProperty("vehicle.make", out _));
        Assert.True(errors.TryGetProperty("interestedServices[1]", out _));
        await using var car = database.Car();
        Assert.False(await car.ConsultationRequests.AnyAsync(r => r.Email == email));
        Assert.Equal(outboxBefore, await core.EmailOutbox.CountAsync());
    }

    [DbFact]
    public async Task The_newest_model_year_is_next_year_by_the_clock()
    {
        // The host's clock is 2026-11-23: 2027 is taken, 2028 is not.
        var next = CarForms.Consultation();
        next["vehicle"]!["year"] = 2027;
        var after = CarForms.Consultation();
        after["vehicle"]!["year"] = 2028;

        using var accepted = await host.Post(ConsultationPath, next);
        using var refused = await host.Post(ConsultationPath, after);

        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var errors = (await FormsHost.AssertProblem(refused, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("vehicle.year", out _));
    }

    [DbFact]
    public async Task The_honeypot_gives_a_400_and_a_second_request_in_ten_minutes_a_429()
    {
        var spam = CarForms.Consultation();
        spam["honeypot"] = "http://spam.example";
        using var honeypot = await host.Post(ConsultationPath, spam);
        await FormsHost.AssertProblem(honeypot, HttpStatusCode.BadRequest);

        var email = Forms.NewEmail();
        using var first = await host.Post(ConsultationPath, CarForms.Consultation(email));
        host.Time.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));
        using var second = await host.Post(ConsultationPath, CarForms.Consultation(email.ToUpperInvariant()));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var problem = await FormsHost.AssertProblem(second, HttpStatusCode.TooManyRequests);
        Assert.Equal("Please wait 10 minutes between requests.", problem.GetProperty("detail").GetString());
    }

    [DbFact]
    public async Task A_quote_request_is_saved_with_no_lines_a_zero_total_and_a_zero_deposit()
    {
        var email = Forms.NewEmail().ToUpperInvariant();
        var client = FormsHost.NewClient();

        using var response = await host.Post(QuotePath, CarForms.Quote(email), client, userAgent: "TestAgent/1.0");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = JsonSerializer.Deserialize<JsonElement>(raw);
        var number = body.GetProperty("quoteNumber").GetString()!;
        Assert.Matches("^[0-9]{8}$", number);
        Assert.Equal("car-install", body.GetProperty("kind").GetString());

        // A request, not a price: no amounts at all (a 0 is never sent as a price), and no deposit.
        Assert.False(body.GetProperty("priced").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("subtotal").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("total").ValueKind);
        Assert.Equal(0m, body.GetProperty("deposit").GetDecimal());
        Assert.Equal(6, body.EnumerateObject().Count());
        Assert.DoesNotContain("\"id\"", raw, StringComparison.OrdinalIgnoreCase);

        await using var car = database.Car();
        var quote = await car.Quotes.Include(q => q.Lines).SingleAsync(q => q.QuoteNumber == number);
        Assert.Equal(QuoteStatus.Pending, quote.Status);
        Assert.Equal(QuoteKinds.CarInstall, quote.Kind);
        Assert.Empty(quote.Lines);
        Assert.Equal((0m, 0m, 0m, 0m), (quote.DiscountPercent, quote.Subtotal, quote.Total, quote.Deposit));
        Assert.Equal(host.Time.GetUtcNow(), quote.CreatedAt);

        var customer = await car.Customers.SingleAsync(c => c.Id == quote.CustomerId);
        Assert.Equal(email.ToLowerInvariant(), customer.Email);
        Assert.Equal("Jane O'Neil", customer.Name);
        Assert.Equal("(555) 123-4567", customer.Phone);
        Assert.Null(customer.AddressLine1);

        var details = JsonNode.Parse(quote.Details)!;
        Assert.Equal("Jane O'Neil", (string?)details["customer"]!["name"]);
        Assert.Equal("(555) 123-4567", (string?)details["customer"]!["phone"]);
        Assert.Equal(2019, (int?)details["vehicle"]!["year"]);
        Assert.Equal(["car-audio", "lighting"], details["services"]!.AsArray().Select(n => (string?)n));
        Assert.Equal("we-supply", (string?)details["equipment"]);
        Assert.Equal("Head unit and a backup camera", (string?)details["description"]);
        Assert.Equal(client, (string?)details["sourceIp"]);
        Assert.Equal("TestAgent/1.0", (string?)details["userAgent"]);
        Assert.Null(details["homeInfo"]);
    }

    [DbFact]
    public async Task A_quote_request_works_when_the_car_catalog_is_empty_and_has_no_deposit_items()
    {
        await using var car = database.Car();
        Assert.Equal(0, await car.CatalogItems.CountAsync());

        using var response = await host.Post(QuotePath, CarForms.Quote());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [DbFact]
    public async Task A_quote_request_queues_one_admin_notice_with_the_car_labels_and_no_money_lines()
    {
        var email = Forms.NewEmail();

        using var response = await host.Post(QuotePath, CarForms.Quote(email));
        var number = (await FormsHost.Json(response)).GetProperty("quoteNumber").GetString()!;

        await using var core = database.Core();
        var rows = await core.EmailOutbox.Where(m => m.Subject.Contains(number)).ToListAsync();
        var admin = Assert.Single(rows);
        Assert.Equal("quote-admin", admin.Template);
        Assert.StartsWith("[car] ", admin.Subject);
        Assert.Contains("Car install", admin.TextBody);
        Assert.Contains("2019 Ford F-150 XLT", admin.TextBody);
        Assert.Contains("Car audio, Lighting and accessories", admin.TextBody);
        Assert.Contains("We supply the parts", admin.TextBody);
        Assert.Contains("Head unit and a backup camera", admin.TextBody);
        Assert.DoesNotContain("Total Cost", admin.TextBody);
        Assert.DoesNotContain("Deposit Required", admin.TextBody);
        Assert.DoesNotContain("Home Info", admin.TextBody);
    }

    [DbFact]
    public async Task A_quote_request_reuses_an_existing_customer_unchanged_and_keeps_the_typed_phone_in_the_details()
    {
        var email = Forms.NewEmail();
        Guid customerId;
        await using (var car = database.Car())
        {
            var existing = new Customer { Name = "Real Owner", Email = email, Phone = "(555) 000-0000" };
            car.Customers.Add(existing);
            await car.SaveChangesAsync();
            customerId = existing.Id;
        }

        using var response = await host.Post(QuotePath, CarForms.Quote(email));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var number = (await FormsHost.Json(response)).GetProperty("quoteNumber").GetString()!;
        await using var read = database.Car();
        var quote = await read.Quotes.SingleAsync(q => q.QuoteNumber == number);
        Assert.Equal(customerId, quote.CustomerId);
        var customer = await read.Customers.SingleAsync(c => c.Id == customerId);
        Assert.Equal("Real Owner", customer.Name);
        Assert.Equal("(555) 000-0000", customer.Phone);
        Assert.Equal("(555) 123-4567", (string?)JsonNode.Parse(quote.Details)!["customer"]!["phone"]);
    }

    [DbFact]
    public async Task A_quote_request_is_never_written_to_the_lan_schema_and_a_lan_customer_is_not_reused()
    {
        var email = Forms.NewEmail();
        await using (var lan = database.Lan())
        {
            lan.Customers.Add(new Customer { Name = "Lan Customer", Email = email });
            await lan.SaveChangesAsync();
        }

        using var response = await host.Post(QuotePath, CarForms.Quote(email));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var number = (await FormsHost.Json(response)).GetProperty("quoteNumber").GetString()!;
        await using var read = database.Car();
        var quote = await read.Quotes.SingleAsync(q => q.QuoteNumber == number);
        Assert.Equal("Jane O'Neil", (await read.Customers.SingleAsync(c => c.Id == quote.CustomerId)).Name);
        await using var lanRead = database.Lan();
        Assert.False(await lanRead.Quotes.AnyAsync(q => q.QuoteNumber == number));
        Assert.Equal(1, await lanRead.Customers.CountAsync(c => c.Email == email));
    }

    [DbTheory]
    [InlineData("drops-only")]
    [InlineData("whole-home")]
    [InlineData("Car-Install")]
    public async Task Only_the_car_install_kind_is_taken(string kind)
    {
        var body = CarForms.Quote();
        body["kind"] = kind;

        using var response = await host.Post(QuotePath, body);

        var errors = (await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("kind", out _));
    }

    [DbFact]
    public async Task A_lan_shaped_quote_is_refused_with_the_car_fields_named_and_lan_fields_are_ignored()
    {
        // Lan's `services` is an object, which is the wrong type for car's list: a 400 keyed by its path.
        using var lanShaped = await host.Post(QuotePath, Forms.DropsOnly());
        var errors = (await FormsHost.AssertProblem(lanShaped, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("services", out _));
        Assert.False(errors.TryGetProperty("homeInfo.stories", out _));

        var noCarFields = Forms.DropsOnly();
        noCarFields.Remove("services");
        using var missing = await host.Post(QuotePath, noCarFields);
        var missingErrors = (await FormsHost.AssertProblem(missing, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(missingErrors.TryGetProperty("kind", out _));
        Assert.True(missingErrors.TryGetProperty("vehicle.year", out _));
        Assert.True(missingErrors.TryGetProperty("services", out _));
        Assert.False(missingErrors.TryGetProperty("homeInfo.stories", out _));

        // A valid car quote that also carries lan's members: they are skipped like any unknown member.
        var body = CarForms.Quote();
        body["homeInfo"] = new JsonObject { ["stories"] = 99 };
        body["runs"] = new JsonObject { ["cat6"] = 5 };
        using var accepted = await host.Post(QuotePath, body);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }

    [DbFact]
    public async Task A_quote_request_has_its_own_cooldown_and_a_taken_number_is_retried()
    {
        host.Numbers.Enqueue("50000001", "50000001", "50000002");
        using var first = await host.Post(QuotePath, CarForms.Quote());
        var email = Forms.NewEmail();
        using var second = await host.Post(QuotePath, CarForms.Quote(email));
        using var third = await host.Post(QuotePath, CarForms.Quote(email));

        Assert.Equal("50000001", (await FormsHost.Json(first)).GetProperty("quoteNumber").GetString());
        Assert.Equal("50000002", (await FormsHost.Json(second)).GetProperty("quoteNumber").GetString());
        var problem = await FormsHost.AssertProblem(third, HttpStatusCode.TooManyRequests);
        Assert.Equal("Please wait 10 minutes between requests.", problem.GetProperty("detail").GetString());
    }

    [DbFact]
    public async Task A_body_over_the_public_cap_is_a_413()
    {
        var body = CarForms.Quote();
        body["description"] = new string('d', 40_000);

        using var response = await host.Post(QuotePath, body);

        await FormsHost.AssertProblem(response, HttpStatusCode.RequestEntityTooLarge);
    }

    [DbFact]
    public async Task The_vehicle_price_list_is_never_published_for_car()
    {
        using var post = await host.Post("/api/car/quotes/pricing", CarForms.Quote());
        using var get = await host.Get("/api/car/quotes/pricing");

        await FormsHost.AssertProblem(post, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(get, HttpStatusCode.NotFound);
    }
}
