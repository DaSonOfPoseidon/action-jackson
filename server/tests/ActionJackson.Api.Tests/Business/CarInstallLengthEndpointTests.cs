using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Business;

// The length of a car install: derived from its quote (the services, the car site's times in core.settings, the vehicle's price
// entry), asked at POST /api/car/appointments/length and taken by the booking. This class changes the car settings row, so it has
// its own database, and every test sets the row it needs first.
public class CarInstallLengthEndpointTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string Length = "/api/car/appointments/length";
    private const string Sentence = "No quote matches that number and email.";

    private readonly FormsHost host = new(database);

    public void Dispose() => host.Dispose();

    private async Task<Quoted> NewQuote(
        string details,
        string kind = QuoteKinds.CarInstall,
        QuoteStatus status = QuoteStatus.Pending,
        string? email = null)
    {
        email = (email ?? Forms.NewEmail()).ToLowerInvariant();
        await using var car = database.Car();
        var customer = await car.Customers.SingleOrDefaultAsync(c => c.Email == email);
        if (customer is null)
        {
            customer = new Customer { Name = "Jane O'Neil", Email = email, Phone = "(555) 000-0000" };
            car.Customers.Add(customer);
        }

        var quote = new Quote { QuoteNumber = UniqueNumber.RandomEightDigits(), CustomerId = customer.Id, Status = status, Kind = kind, Details = details };
        car.Quotes.Add(quote);
        await car.SaveChangesAsync();
        return new Quoted(quote.QuoteNumber, email, quote.Id, customer.Id);
    }

    private static JsonObject Ask(Quoted quote) => new() { ["quoteNumber"] = quote.Number, ["email"] = quote.Email };

    private async Task<int> LengthOf(Quoted quote)
    {
        using var response = await host.Post(Length, Ask(quote), FormsHost.NewClient());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await FormsHost.Json(response);
        Assert.Equal(["durationMinutes"], body.EnumerateObject().Select(member => member.Name));
        return body.GetProperty("durationMinutes").GetInt32();
    }

    private async Task<TimeSpan> Book(Quoted quote)
    {
        using var response = await host.Post(
            "/api/car/appointments",
            Bookings.Body(quote, Bookings.NextDay(database), "09:00", BookingKinds.CarInstall),
            FormsHost.NewClient());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var booked = await FormsHost.Json(response);
        return booked.GetProperty("endsAt").GetDateTimeOffset() - booked.GetProperty("startsAt").GetDateTimeOffset();
    }

    [DbFact]
    public async Task With_nothing_stored_every_service_takes_two_hours_and_the_sum_is_rounded_up_and_held_to_8_hours()
    {
        await VehiclePriceRows.SetSettingsAsync(database, """{"laborRate": 50}""");

        Assert.Equal(120, await LengthOf(await NewQuote(CarBookingEndpointTests.CarDetails("car-audio"))));
        Assert.Equal(240, await LengthOf(await NewQuote(CarBookingEndpointTests.CarDetails("car-audio", "security"))));
        Assert.Equal(480, await LengthOf(await NewQuote(CarBookingEndpointTests.CarDetails("car-audio", "security", "remote-start", "lighting"))));
        Assert.Equal(120, await LengthOf(await NewQuote("{}")));
    }

    [DbFact]
    public async Task The_stored_times_the_vehicles_entry_and_the_rounding_all_apply()
    {
        var make = VehiclePriceRows.Name("Len");
        await VehiclePriceRows.SetSettingsAsync(database, """{"installMinutes": {"car-audio": 90, "security": 30, "lighting": 45, "remote-start": "soon"}}""");
        var audio = await VehiclePriceRows.PriceAsync(database, make, "Civic", "car-audio", 2018, 2022);
        var security = await VehiclePriceRows.PriceAsync(database, make, "Civic", "security", 2018, 2022);
        await VehiclePriceRows.AdjustAsync(database, audio, 30);
        await VehiclePriceRows.AdjustAsync(database, security, -45);

        // car-audio 90 + 30 = 120, security 30 - 45 stops at 0: 120 minutes. The make and model match by key, not by case or spaces.
        Assert.Equal(120, await LengthOf(await NewQuote(CarBookingEndpointTests.CarDetails(2020, make.ToUpperInvariant(), "CIVIC", "car-audio", "security"))));

        // A year the entry does not hold, and another model, have no adjustment: 90 + 30 = 120.
        Assert.Equal(120, await LengthOf(await NewQuote(CarBookingEndpointTests.CarDetails(2023, make, "Civic", "car-audio", "security"))));
        Assert.Equal(120, await LengthOf(await NewQuote(CarBookingEndpointTests.CarDetails(2020, make, "Accord", "car-audio", "security"))));

        // A stored time that is not a number counts as 2 hours: lighting 45 + remote-start 120 = 165, rounded up to 180.
        Assert.Equal(180, await LengthOf(await NewQuote(CarBookingEndpointTests.CarDetails("lighting", "remote-start"))));
    }

    [DbFact]
    public async Task A_booking_takes_the_length_the_endpoint_gives_and_a_change_applies_to_the_next_booking_only()
    {
        await VehiclePriceRows.SetSettingsAsync(database, """{"installMinutes": {"car-audio": 60}}""");
        var first = await NewQuote(CarBookingEndpointTests.CarDetails("car-audio"));
        Assert.Equal(60, await LengthOf(first));
        Assert.Equal(TimeSpan.FromHours(1), await Book(first));

        await VehiclePriceRows.SetSettingsAsync(database, """{"installMinutes": {"car-audio": 240}}""");
        var second = await NewQuote(CarBookingEndpointTests.CarDetails("car-audio"));
        Assert.Equal(240, await LengthOf(second));
        Assert.Equal(TimeSpan.FromHours(4), await Book(second));

        // The first appointment still has the length it was booked with.
        await using var car = database.Car();
        var kept = await car.Appointments.SingleAsync(a => a.QuoteId == first.QuoteId);
        Assert.Equal(TimeSpan.FromHours(1), kept.EndsAt - kept.StartsAt);
    }

    [DbFact]
    public async Task A_booking_is_never_refused_for_its_length_whatever_the_times_come_to()
    {
        var quote = await NewQuote(CarBookingEndpointTests.CarDetails("car-audio", "security", "remote-start", "lighting"));
        var none = await NewQuote(CarBookingEndpointTests.CarDetails("car-audio"));

        // Four services of 8 hours each hold at the 8 hours the contract allows, and a service of 0 minutes at the 1 hour it allows.
        await VehiclePriceRows.SetSettingsAsync(
            database,
            """{"installMinutes": {"car-audio": 480, "security": 480, "remote-start": 480, "lighting": 480}}""");
        Assert.Equal(480, await LengthOf(quote));
        Assert.Equal(TimeSpan.FromHours(8), await Book(quote));

        await VehiclePriceRows.SetSettingsAsync(database, """{"installMinutes": {"car-audio": 0}}""");
        Assert.Equal(60, await LengthOf(none));
        Assert.Equal(TimeSpan.FromHours(1), await Book(none));
    }

    [DbFact]
    public async Task A_quote_made_through_the_public_form_is_read_for_its_services_and_its_vehicle()
    {
        var make = VehiclePriceRows.Name("Pub");
        await VehiclePriceRows.SetSettingsAsync(database, """{"installMinutes": {"car-audio": 60, "lighting": 30}}""");
        var entry = await VehiclePriceRows.PriceAsync(database, make, "F-150", "car-audio", 2018, 2022);
        await VehiclePriceRows.AdjustAsync(database, entry, 45);
        var email = Forms.NewEmail();
        var body = CarForms.Quote(email);
        body["vehicle"] = new JsonObject { ["year"] = 2019, ["make"] = make, ["model"] = "f 150", ["trim"] = "XLT" };

        using var created = await host.Post("/api/car/quotes", body, FormsHost.NewClient());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var number = (await FormsHost.Json(created)).GetProperty("quoteNumber").GetString()!;

        // car-audio 60 + 45 and lighting 30 are 135 minutes: 3 hours.
        using var length = await host.Post(Length, new JsonObject { ["quoteNumber"] = number, ["email"] = email }, FormsHost.NewClient());
        Assert.Equal(HttpStatusCode.OK, length.StatusCode);
        Assert.Equal(180, (await FormsHost.Json(length)).GetProperty("durationMinutes").GetInt32());
    }

    [DbFact]
    public async Task Every_quote_that_cannot_be_booked_is_the_same_404_as_a_booking_gives()
    {
        await VehiclePriceRows.SetSettingsAsync(database, """{"laborRate": 50}""");
        var details = CarBookingEndpointTests.CarDetails("car-audio");
        var good = await NewQuote(details);
        var consult = await NewQuote(details, kind: "drops-only");
        var rejected = await NewQuote(details, status: QuoteStatus.Rejected);
        var completed = await NewQuote(details, status: QuoteStatus.Completed);
        var lanQuote = await Bookings.NewQuote(database);
        var otherEmail = Ask(good);
        otherEmail["email"] = Forms.NewEmail();
        var unknown = Ask(good);
        unknown["quoteNumber"] = "00000000";

        foreach (var body in new[] { Ask(consult), Ask(rejected), Ask(completed), Ask(new Quoted(lanQuote.Number, lanQuote.Email, lanQuote.QuoteId, lanQuote.CustomerId)), otherEmail, unknown })
        {
            using var response = await host.Post(Length, body, FormsHost.NewClient());
            var problem = await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
            Assert.Equal(Sentence, problem.GetProperty("detail").GetString());
        }

        // The booking says the same for an unknown quote.
        var booking = Bookings.Body(good, Bookings.NextDay(database), "09:00", BookingKinds.CarInstall);
        booking["quoteNumber"] = "00000000";
        using var booked = await host.Post("/api/car/appointments", booking, FormsHost.NewClient());
        var bookingProblem = await FormsHost.AssertProblem(booked, HttpStatusCode.NotFound);
        Assert.Equal(Sentence, bookingProblem.GetProperty("detail").GetString());

        Assert.Equal(120, await LengthOf(good));
    }

    [DbFact]
    public async Task The_email_is_matched_like_a_booking_matches_it()
    {
        var quote = await NewQuote(CarBookingEndpointTests.CarDetails("car-audio"));
        var body = Ask(quote);
        body["email"] = $"  {quote.Email.ToUpperInvariant()} ";

        using var response = await host.Post(Length, body, FormsHost.NewClient());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [DbTheory]
    [InlineData(null, "a@example.com", "quoteNumber")]
    [InlineData("1234567", "a@example.com", "quoteNumber")]
    [InlineData("12345678", null, "email")]
    [InlineData("12345678", "nope", "email")]
    public async Task A_bad_number_or_email_is_a_400_on_its_field(string? number, string? email, string field)
    {
        using var response = await host.Post(Length, new JsonObject { ["quoteNumber"] = number, ["email"] = email }, FormsHost.NewClient());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await FormsHost.Json(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty(field, out _));
    }

    [DbFact]
    public async Task A_body_that_is_not_json_is_a_400_and_lan_has_no_such_route()
    {
        using var text = await host.PostText(Length, "not json", FormsHost.NewClient());
        using var lan = await host.Post("/api/lan/appointments/length", new JsonObject { ["quoteNumber"] = "12345678", ["email"] = "a@example.com" }, FormsHost.NewClient());

        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, lan.StatusCode);
    }

    [DbFact]
    public async Task The_length_is_rate_limited_like_the_availability_list_of_one_client()
    {
        var client = FormsHost.NewClient();
        var body = new JsonObject { ["quoteNumber"] = "00000000", ["email"] = "a@example.com" };
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 31; i++)
        {
            using var response = await host.Post(Length, body, client);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(30, statuses.Count(status => status == HttpStatusCode.NotFound));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }
}
