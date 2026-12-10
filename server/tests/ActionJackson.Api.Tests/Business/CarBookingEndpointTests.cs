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

// Availability and booking of the car site: /api/car/availability and /api/car/appointments, against car's own
// seeded hours (every day 08:00 to 18:00 on the hour), car's own quotes and the car schema.
public class CarBookingEndpointTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string Path = "/api/car/appointments";

    private static readonly string[] EveryHour =
        [.. Enumerable.Range(8, 11).Select(hour => $"{hour:00}:00")];

    private readonly FormsHost host = new(database);

    public void Dispose() => host.Dispose();

    // A car customer's quote of its own, made directly in the car schema.
    private async Task<Quoted> NewCarQuote(
        string kind = QuoteKinds.CarInstall,
        QuoteStatus status = QuoteStatus.Pending,
        string? email = null,
        string? details = null)
    {
        email = (email ?? Forms.NewEmail()).ToLowerInvariant();
        await using var car = database.Car();
        var customer = await car.Customers.SingleOrDefaultAsync(c => c.Email == email);
        if (customer is null)
        {
            customer = new Customer { Name = "Jane O'Neil", Email = email, Phone = "(555) 000-0000" };
            car.Customers.Add(customer);
        }

        var quote = new Quote { QuoteNumber = UniqueNumber.RandomEightDigits(), CustomerId = customer.Id, Status = status, Kind = kind, Details = details ?? "{}" };
        car.Quotes.Add(quote);
        await car.SaveChangesAsync();
        return new Quoted(quote.QuoteNumber, email, quote.Id, customer.Id);
    }

    private static JsonObject Body(Quoted quote, DateOnly date, string time = "09:00", string kind = BookingKinds.CarConsult, int? minutes = null)
    {
        var body = Bookings.Body(quote, date, time, kind);
        if (minutes is { } value)
        {
            body["durationMinutes"] = value;
        }

        return body;
    }

    // The details a car quote's create stores, as far as the install's length reads them: a vehicle and the chosen services.
    internal static string CarDetails(params string[] services) => CarDetails(2020, "Honda", "Civic", services);

    internal static string CarDetails(int year, string make, string model, params string[] services) =>
        new JsonObject
        {
            ["vehicle"] = new JsonObject { ["year"] = year, ["make"] = make, ["model"] = model },
            ["services"] = new JsonArray([.. services.Select(service => (JsonNode)JsonValue.Create(service)!)]),
        }.ToJsonString();

    private static string Url(string from, string to, string kind = BookingKinds.CarConsult, string? extra = null) =>
        $"/api/car/availability?from={from}&to={to}&kind={kind}{extra}";

    private static async Task<JsonElement> ErrorsOf(HttpResponseMessage response) =>
        (await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest)).GetProperty("errors");

    private static string[] StartsOn(JsonElement body, string date) =>
        [.. body.GetProperty("days").EnumerateArray()
            .Single(day => day.GetProperty("date").GetString() == date)
            .GetProperty("starts").EnumerateArray().Select(start => start.GetString()!)];

    [DbFact]
    public async Task The_seeded_hours_list_every_hour_from_eight_to_six_for_a_consult_and_an_install()
    {
        using var consult = await host.Get(Url("2027-01-05", "2027-01-05"));
        using var install = await host.Get(Url("2027-01-05", "2027-01-05", BookingKinds.CarInstall));

        Assert.Equal(HttpStatusCode.OK, consult.StatusCode);
        Assert.Equal(EveryHour, StartsOn(await FormsHost.Json(consult), "2027-01-05"));
        Assert.Equal(EveryHour, StartsOn(await FormsHost.Json(install), "2027-01-05"));
    }

    [DbFact]
    public async Task The_kinds_are_cars_own_and_a_lan_kind_is_refused()
    {
        using var lan = await host.Get(Url("2027-01-05", "2027-01-05", "survey"));
        using var missing = await host.Get("/api/car/availability?from=2027-01-05&to=2027-01-05");

        Assert.True((await ErrorsOf(lan)).TryGetProperty("kind", out _));
        Assert.True((await ErrorsOf(missing)).TryGetProperty("kind", out _));
    }

    [DbFact]
    public async Task A_duration_is_taken_for_an_install_only_and_between_60_and_480()
    {
        using var consult = await host.Get(Url("2027-01-05", "2027-01-05", extra: "&durationMinutes=60"));
        using var tooShort = await host.Get(Url("2027-01-05", "2027-01-05", BookingKinds.CarInstall, "&durationMinutes=59"));
        using var tooLong = await host.Get(Url("2027-01-05", "2027-01-05", BookingKinds.CarInstall, "&durationMinutes=481"));
        using var longest = await host.Get(Url("2027-01-05", "2027-01-05", BookingKinds.CarInstall, "&durationMinutes=480"));

        var refused = await ErrorsOf(consult);
        Assert.Equal("Only an install takes a duration.", refused.GetProperty("durationMinutes")[0].GetString());
        Assert.True((await ErrorsOf(tooShort)).TryGetProperty("durationMinutes", out _));
        Assert.True((await ErrorsOf(tooLong)).TryGetProperty("durationMinutes", out _));
        Assert.Equal(HttpStatusCode.OK, longest.StatusCode);
    }

    [DbFact]
    public async Task A_booked_install_takes_its_hours_from_the_list_of_another_install_but_not_the_day()
    {
        // Two services at the default 2 hours each: the install is 4 hours, 09:00 to 13:00.
        var quote = await NewCarQuote(details: CarDetails("car-audio", "remote-start"));
        var date = Bookings.NextDay(database);
        using var booked = await host.Post(Path, Body(quote, date, "09:00", BookingKinds.CarInstall));
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);

        using var response = await host.Get(Url(Bookings.Text(date), Bookings.Text(date), BookingKinds.CarConsult));

        var starts = StartsOn(await FormsHost.Json(response), Bookings.Text(date));
        Assert.DoesNotContain("09:00", starts);
        Assert.DoesNotContain("10:00", starts);
        Assert.DoesNotContain("11:00", starts);
        Assert.DoesNotContain("12:00", starts);
        Assert.Contains("08:00", starts);
        Assert.Contains("13:00", starts);
        Assert.Contains("18:00", starts);
    }

    [DbFact]
    public async Task A_consult_is_booked_in_the_car_schema_for_one_hour_with_its_history_and_both_emails()
    {
        var quote = await NewCarQuote();
        var date = Bookings.NextDay(database);
        var client = FormsHost.NewClient();
        var body = Body(quote, date, "09:00");
        body["phone"] = "(555) 123-4567";
        body["notes"] = "Side gate is open";

        using var response = await host.Post(Path, body, client, userAgent: new string('u', 300));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await FormsHost.Json(response);
        Assert.Equal(quote.Number, json.GetProperty("reference").GetString());
        Assert.Equal("car-consult", json.GetProperty("kind").GetString());
        Assert.Equal(DateTimeOffset.Parse($"{date:yyyy-MM-dd}T09:00:00-06:00"), json.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(DateTimeOffset.Parse($"{date:yyyy-MM-dd}T10:00:00-06:00"), json.GetProperty("endsAt").GetDateTimeOffset());
        Assert.Equal(4, json.EnumerateObject().Count());

        await using var car = database.Car();
        var appointment = await car.Appointments.Include(a => a.History).SingleAsync(a => a.QuoteId == quote.QuoteId);
        Assert.Equal(quote.CustomerId, appointment.CustomerId);
        Assert.Equal(AppointmentStatus.Scheduled, appointment.Status);
        Assert.Equal(BookingKinds.CarConsult, appointment.Kind);
        Assert.Equal(BusinessTime.ToInstant(date, new TimeOnly(10, 0)), appointment.EndsAt);
        Assert.Equal("Side gate is open", appointment.Notes);
        Assert.Equal(client, appointment.SourceIp);
        Assert.Equal(200, appointment.UserAgent!.Length);
        Assert.Equal("(555) 123-4567", (string?)JsonNode.Parse(appointment.Details)!["phone"]);
        var entry = Assert.Single(appointment.History);
        Assert.Equal("customer", entry.Actor);

        await using var core = database.Core();
        var rows = await core.EmailOutbox.Where(m => m.Subject.Contains(quote.Number) || m.ToAddress == quote.Email).ToListAsync();
        Assert.Single(rows, m => m.Template == "booking-confirmation");
        var admin = Assert.Single(rows, m => m.Template == "booking-admin");
        Assert.StartsWith("[car] ", admin.Subject);
        Assert.Contains("Appointment: Consultation (1 hour)", admin.TextBody);
    }

    private static TimeSpan LengthOf(JsonElement booked) =>
        booked.GetProperty("endsAt").GetDateTimeOffset() - booked.GetProperty("startsAt").GetDateTimeOffset();

    [DbFact]
    public async Task An_install_takes_the_length_of_its_quote_and_a_quote_with_no_details_takes_two_hours()
    {
        var plain = await NewCarQuote();
        var single = await NewCarQuote(details: CarDetails("security"));
        var three = await NewCarQuote(details: CarDetails("car-audio", "remote-start", "security"));

        using var first = await host.Post(Path, Body(plain, Bookings.NextDay(database), "09:00", BookingKinds.CarInstall));
        using var second = await host.Post(Path, Body(single, Bookings.NextDay(database), "09:00", BookingKinds.CarInstall));
        using var third = await host.Post(Path, Body(three, Bookings.NextDay(database), "09:00", BookingKinds.CarInstall));

        // The three services are 6 hours at the default 2 each.
        Assert.Equal(TimeSpan.FromHours(2), LengthOf(await FormsHost.Json(first)));
        Assert.Equal(TimeSpan.FromHours(2), LengthOf(await FormsHost.Json(second)));
        Assert.Equal(TimeSpan.FromHours(6), LengthOf(await FormsHost.Json(third)));
    }

    [DbTheory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(480)]
    [InlineData(481)]
    public async Task A_car_install_with_a_duration_in_its_body_is_a_400_whatever_it_is(int minutes)
    {
        var quote = await NewCarQuote();
        var date = Bookings.NextDay(database);

        using var response = await host.Post(Path, Body(quote, date, "08:00", BookingKinds.CarInstall, minutes));

        var errors = await ErrorsOf(response);
        Assert.Equal("The install's length comes from its quote.", errors.GetProperty("durationMinutes")[0].GetString());
        await using var car = database.Car();
        Assert.Equal(0, await car.Appointments.CountAsync(a => a.QuoteId == quote.QuoteId));
    }

    [DbFact]
    public async Task An_install_need_not_start_at_opening_and_does_not_take_the_day()
    {
        var date = Bookings.NextDay(database);
        var first = await NewCarQuote();
        var second = await NewCarQuote();

        using var install = await host.Post(Path, Body(first, date, "12:00", BookingKinds.CarInstall));
        using var consult = await host.Post(Path, Body(second, date, "09:00"));

        Assert.Equal(HttpStatusCode.Created, install.StatusCode);
        Assert.Equal(HttpStatusCode.Created, consult.StatusCode);
    }

    [DbFact]
    public async Task An_overlap_with_another_car_appointment_is_a_409_and_touching_is_fine()
    {
        var date = Bookings.NextDay(database);
        var one = await NewCarQuote();
        var two = await NewCarQuote();
        var three = await NewCarQuote();
        using var held = await host.Post(Path, Body(one, date, "09:00", BookingKinds.CarInstall));

        using var overlap = await host.Post(Path, Body(two, date, "10:00"));
        using var touching = await host.Post(Path, Body(three, date, "11:00"));

        Assert.Equal(HttpStatusCode.Created, held.StatusCode);
        var problem = await FormsHost.AssertProblem(overlap, HttpStatusCode.Conflict);
        Assert.Equal("That time isn't available.", problem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Created, touching.StatusCode);
    }

    [DbFact]
    public async Task A_lan_appointment_at_the_same_time_does_not_block_a_car_booking()
    {
        var date = Bookings.NextDay(database);
        await Bookings.Existing(database, date, 9, 12, BookingKinds.WholeHomeInstall);
        var quote = await NewCarQuote();

        using var response = await host.Post(Path, Body(quote, date, "09:00"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [DbFact]
    public async Task A_second_blocking_appointment_for_one_quote_is_a_409()
    {
        var quote = await NewCarQuote();
        using var first = await host.Post(Path, Body(quote, Bookings.NextDay(database), "09:00"));
        host.Time.Advance(TimeSpan.FromHours(25));

        using var second = await host.Post(Path, Body(quote, Bookings.NextDay(database), "09:00", BookingKinds.CarInstall));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var problem = await FormsHost.AssertProblem(second, HttpStatusCode.Conflict);
        Assert.Equal("This quote already has an appointment.", problem.GetProperty("detail").GetString());
    }

    [DbFact]
    public async Task A_second_booking_by_one_email_in_24_hours_is_a_429()
    {
        var email = Forms.NewEmail();
        var first = await NewCarQuote(email: email);
        var second = await NewCarQuote(email: email);
        using var booked = await host.Post(Path, Body(first, Bookings.NextDay(database)));

        using var again = await host.Post(Path, Body(second, Bookings.NextDay(database)));

        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        await FormsHost.AssertProblem(again, HttpStatusCode.TooManyRequests);
    }

    [DbFact]
    public async Task An_install_needs_a_car_install_quote()
    {
        var odd = await NewCarQuote(kind: "drops-only");

        using var response = await host.Post(Path, Body(odd, Bookings.NextDay(database), "09:00", BookingKinds.CarInstall));
        using var consult = await host.Post(Path, Body(odd, Bookings.NextDay(database), "09:00"));

        var errors = await ErrorsOf(response);
        Assert.Equal("Install needs a Car install quote.", errors.GetProperty("kind")[0].GetString());
        Assert.Equal(HttpStatusCode.Created, consult.StatusCode);
    }

    [DbFact]
    public async Task A_lan_quote_number_or_the_wrong_email_or_a_rejected_quote_cannot_be_booked()
    {
        var lanQuote = await Bookings.NewQuote(database);
        var carQuote = await NewCarQuote();
        var rejected = await NewCarQuote(status: QuoteStatus.Rejected);
        var wrongEmail = Body(carQuote, Bookings.NextDay(database));
        wrongEmail["email"] = Forms.NewEmail();

        using var lan = await host.Post(Path, Body(lanQuote, Bookings.NextDay(database)));
        using var wrong = await host.Post(Path, wrongEmail);
        using var closed = await host.Post(Path, Body(rejected, Bookings.NextDay(database)));

        await FormsHost.AssertProblem(lan, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(wrong, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(closed, HttpStatusCode.Conflict);
        await using var lanDb = database.Lan();
        Assert.Equal(0, await lanDb.Appointments.CountAsync(a => a.QuoteId == lanQuote.QuoteId));
    }

    [DbFact]
    public async Task A_lan_kind_is_a_400_on_the_car_route_and_a_car_kind_on_the_lan_route()
    {
        var carQuote = await NewCarQuote();
        var lanQuote = await Bookings.NewQuote(database);

        using var lanKind = await host.Post(Path, Body(carQuote, Bookings.NextDay(database), kind: BookingKinds.Survey));
        using var carKind = await host.Post(Bookings.Path, Bookings.Body(lanQuote, Bookings.NextDay(database), kind: BookingKinds.CarConsult));

        Assert.True((await ErrorsOf(lanKind)).TryGetProperty("kind", out _));
        Assert.True((await ErrorsOf(carKind)).TryGetProperty("kind", out _));
    }

    [DbFact]
    public async Task A_booking_with_a_key_replays_on_car_and_its_receipt_names_the_car_site()
    {
        var quote = await NewCarQuote();
        var key = Guid.NewGuid().ToString("D");
        var body = Body(quote, Bookings.NextDay(database));
        Task<HttpResponseMessage> Send() => host.Post(Path, body, configure: r => r.Headers.TryAddWithoutValidation("Idempotency-Key", key));

        using var first = await Send();
        using var second = await Send();

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.True(second.Headers.TryGetValues("Idempotent-Replayed", out var values) && values.Contains("true"));
        await using var car = database.Car();
        Assert.Equal(1, await car.Appointments.CountAsync(a => a.QuoteId == quote.QuoteId));
        await using var core = database.Core();
        var receipt = await core.EdgeReceipts.SingleAsync(r => r.IdempotencyKey == key);
        Assert.Equal(Site.Car, receipt.Site);
        Assert.Equal("POST /api/car/appointments", receipt.Endpoint);
    }

    [DbFact]
    public async Task A_date_outside_the_window_is_refused_like_lans()
    {
        var quote = await NewCarQuote();

        using var past = await host.Post(Path, Body(quote, new DateOnly(2026, 11, 20)));
        using var far = await host.Post(Path, Body(quote, new DateOnly(2027, 3, 1)));

        Assert.True((await ErrorsOf(past)).TryGetProperty("date", out _));
        Assert.True((await ErrorsOf(far)).TryGetProperty("date", out _));
    }
}
