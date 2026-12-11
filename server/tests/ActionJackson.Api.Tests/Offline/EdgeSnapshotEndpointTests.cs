using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Api.Tests.Platform;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Offline;

// GET /internal/edge/snapshot: only the edge may ask, and what it gets is the one contract of Core's EdgeSnapshot.
public class EdgeSnapshotEndpointTests
{
    private const string Path = "/internal/edge/snapshot";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static async Task<(EdgeSnapshot Snapshot, string Raw, HttpResponseMessage Response)> Fetch(FormsHost host)
    {
        var response = await host.Get(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        return (EdgeSnapshot.Read(raw), raw, response);
    }

    // An appointment of a customer of its own, written straight to the database.
    private static async Task<Guid> Hold(
        BusinessDbContext db,
        DateTimeOffset start,
        int hours = 1,
        string kind = BookingKinds.Survey,
        AppointmentStatus status = AppointmentStatus.Scheduled)
    {
        var customer = new Customer { Name = "Someone Else", Email = Forms.NewEmail(), Phone = "(555) 000-1111" };
        var appointment = new Appointment
        {
            CustomerId = customer.Id,
            Kind = kind,
            StartsAt = start,
            EndsAt = start.AddHours(hours),
            Status = status,
            Notes = "Gate code 4455",
        };
        db.Customers.Add(customer);
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private static DateTimeOffset At(DateOnly date, int hour, int minute = 0) => BusinessTime.ToInstant(date, new TimeOnly(hour, minute));

    // The request an untrusted caller makes: no edge key, or the given values of it.
    private static HttpRequestMessage Unkeyed(HttpMethod method, params string[] keys)
    {
        var request = new HttpRequestMessage(method, Path);
        if (keys.Length > 0)
        {
            request.Headers.TryAddWithoutValidation(EdgeOptions.KeyHeader, keys);
        }

        return request;
    }

    // ---- who may ask ----

    // No database is touched by these: the connection string points at a port nothing listens on, so any read would be a 500.
    private static WebApplicationFactory<Program> UnreachableDatabase(string? edgeKey) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=2");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            if (edgeKey is not null)
            {
                builder.UseSetting("Edge:Key", edgeKey);
            }
        });

    private static async Task AssertLooksUnmapped(HttpResponseMessage response, HttpClient client)
    {
        using var unmapped = await client.GetAsync("/internal/edge/no-such-snapshot");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(unmapped.StatusCode, response.StatusCode);
        Assert.Equal(unmapped.Content.Headers.ContentType?.MediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.False(response.Headers.Contains("Cache-Control") && response.Headers.CacheControl?.NoStore == true);
        var expected = JsonNode.Parse(await unmapped.Content.ReadAsStringAsync())!.AsObject();
        var actual = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        expected.Remove("traceId");
        actual.Remove("traceId");
        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
    }

    [Fact]
    public async Task A_request_without_exactly_one_valid_key_is_a_404_like_an_unmapped_path_and_reads_nothing()
    {
        var key = PlatformHost.NewKey();
        using var factory = UnreachableDatabase(key);
        using var client = factory.CreateClient();
        var requests = new List<HttpRequestMessage>
        {
            Unkeyed(HttpMethod.Get),
            Unkeyed(HttpMethod.Get, PlatformHost.NewKey()),
            Unkeyed(HttpMethod.Get, key, key),
            Unkeyed(HttpMethod.Get, key, PlatformHost.NewKey()),
            Unkeyed(HttpMethod.Get, string.Empty),
            Unkeyed(HttpMethod.Get, key[..^1]),
            Unkeyed(HttpMethod.Get, key + "x"),
            Unkeyed(HttpMethod.Get, key.ToLowerInvariant() == key ? key.ToUpperInvariant() : key.ToLowerInvariant()),
            Unkeyed(HttpMethod.Post),
            Unkeyed(HttpMethod.Put),
            Unkeyed(HttpMethod.Delete),
            Unkeyed(HttpMethod.Head),
        };

        foreach (var request in requests)
        {
            using var response = await client.SendAsync(request);
            if (request.Method == HttpMethod.Head)
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                continue;
            }

            await AssertLooksUnmapped(response, client);
        }
    }

    [Fact]
    public async Task A_client_ip_header_alone_does_not_make_a_request_the_edge()
    {
        using var factory = UnreachableDatabase(PlatformHost.NewKey());
        using var client = factory.CreateClient();
        var request = Unkeyed(HttpMethod.Get);
        request.Headers.TryAddWithoutValidation(EdgeOptions.ClientIpHeader, "192.168.1.5");
        request.Headers.TryAddWithoutValidation(EdgeOptions.ProtoHeader, "https");

        using var response = await client.SendAsync(request);

        await AssertLooksUnmapped(response, client);
    }

    [Fact]
    public async Task A_request_carrying_the_admin_cookie_but_no_key_is_the_same_404_with_no_cookie_set()
    {
        using var factory = UnreachableDatabase(PlatformHost.NewKey());
        using var client = factory.CreateClient();
        var request = Unkeyed(HttpMethod.Get);
        request.Headers.TryAddWithoutValidation("Cookie", "__Host-aj-admin=forged; __Host-aj-af=x");

        using var response = await client.SendAsync(request);

        await AssertLooksUnmapped(response, client);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_no_edge_key_set_on_the_api_nothing_is_trusted_whatever_a_request_sends(bool sendsAKey)
    {
        using var factory = UnreachableDatabase(null);
        using var client = factory.CreateClient();
        var request = sendsAKey ? Unkeyed(HttpMethod.Get, PlatformHost.NewKey()) : Unkeyed(HttpMethod.Get);

        using var response = await client.SendAsync(request);

        await AssertLooksUnmapped(response, client);
    }

    [Fact]
    public async Task The_valid_key_reaches_the_database_and_a_failure_there_is_the_usual_500_problem()
    {
        var key = PlatformHost.NewKey();
        using var factory = UnreachableDatabase(key);
        using var client = factory.CreateClient();
        var request = Unkeyed(HttpMethod.Get, key);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(key, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Port=1", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_valid_key_on_another_method_is_a_405_and_never_reads()
    {
        var key = PlatformHost.NewKey();
        using var factory = UnreachableDatabase(key);
        using var client = factory.CreateClient();

        using var post = await client.SendAsync(Unkeyed(HttpMethod.Post, key));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
    }

    [Fact]
    public void The_snapshot_is_mapped_outside_api_and_every_api_route_stays_under_api()
    {
        using var factory = UnreachableDatabase(null);
        using var client = factory.CreateClient();
        var endpoints = factory.Services
            .GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .ToList();

        // The admin's cookie authentication never runs for it, so a cookie is never read, renewed or cleared on this path.
        var snapshot = factory.Services
            .GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.RawText == Path);
        Assert.NotNull(snapshot.Metadata.GetMetadata<ActionJackson.Api.Admin.NoCookieAuthentication>());

        // The routes outside /api are exactly these two: the edge forwards only /api, so only they can never be asked through it.
        var outside = endpoints.Where(route => !route.StartsWith("/api", StringComparison.OrdinalIgnoreCase)).Order().ToList();
        Assert.Equal(["/healthz", Path], outside);
    }

    // ---- what it holds ----

    [DbFact]
    public async Task The_valid_key_gets_both_sites_as_uncached_json_the_contract_reads()
    {
        await using var owned = await OwnDatabase.Create();
        using var host = new FormsHost(owned.Database);

        var (snapshot, raw, response) = await Fetch(host);

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(1, snapshot.Version);
        Assert.Equal(host.Time.GetUtcNow(), snapshot.AsOf);
        Assert.Equal(7, snapshot.Lan.Rules.Count);
        Assert.Equal(7, snapshot.Car.Rules.Count);
        Assert.Equal(PriceCodes.All.Count, snapshot.Lan.Prices.Count);
        Assert.Empty(snapshot.Car.Prices);
        Assert.Empty(snapshot.Lan.VehiclePrices);
        Assert.Null(snapshot.Lan.InstallMinutes);
        Assert.Null(snapshot.Lan.LaborRate);
        Assert.Equal(raw, snapshot.ToJson());
    }

    [DbFact]
    public async Task A_lan_booking_blackout_and_rule_are_only_under_lan_and_a_car_one_only_under_car()
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        var lanDay = new DateOnly(2026, 12, 1);
        var carDay = new DateOnly(2026, 12, 2);
        await using (var lan = database.Lan())
        {
            await Hold(lan, At(lanDay, 10), 2, BookingKinds.Survey);
            lan.BlackoutDates.Add(new BlackoutDate { Date = new DateOnly(2026, 12, 24), Reason = "Lan holiday" });
            var tuesday = await lan.AvailabilityRules.SingleAsync(rule => rule.DayOfWeek == 2);
            tuesday.Opens = new TimeOnly(10, 0);
            await lan.SaveChangesAsync();
        }

        await using (var car = database.Car())
        {
            await Hold(car, At(carDay, 14), 3, BookingKinds.CarInstall);
            car.BlackoutDates.Add(new BlackoutDate { Date = new DateOnly(2026, 12, 31), Reason = "Car holiday" });
            var wednesday = await car.AvailabilityRules.SingleAsync(rule => rule.DayOfWeek == 3);
            wednesday.SlotMinutes = 30;
            await car.SaveChangesAsync();
        }

        using var host = new FormsHost(database);
        var (snapshot, raw, _) = await Fetch(host);

        var lanSlot = Assert.Single(snapshot.Lan.Booked);
        Assert.Equal((At(lanDay, 10), At(lanDay, 12), BookingKinds.Survey), (lanSlot.StartsAt, lanSlot.EndsAt, lanSlot.Kind));
        var carSlot = Assert.Single(snapshot.Car.Booked);
        Assert.Equal((At(carDay, 14), At(carDay, 17), BookingKinds.CarInstall), (carSlot.StartsAt, carSlot.EndsAt, carSlot.Kind));
        Assert.Equal([new DateOnly(2026, 12, 24)], snapshot.Lan.Blackouts);
        Assert.Equal([new DateOnly(2026, 12, 31)], snapshot.Car.Blackouts);
        Assert.Equal(new TimeOnly(10, 0), snapshot.Lan.Rules.Single(rule => rule.DayOfWeek == 2).Opens);
        Assert.Equal(new TimeOnly(8, 0), snapshot.Car.Rules.Single(rule => rule.DayOfWeek == 2).Opens);
        Assert.Equal(30, snapshot.Car.Rules.Single(rule => rule.DayOfWeek == 3).SlotMinutes);
        Assert.Equal(60, snapshot.Lan.Rules.Single(rule => rule.DayOfWeek == 3).SlotMinutes);

        // Nothing but a start, an end and a kind of an appointment, and no word of a reason.
        Assert.DoesNotContain("Someone Else", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Gate code", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("holiday", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("555", raw, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task A_booked_slot_has_exactly_a_start_an_end_and_a_kind_and_the_text_has_no_id()
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        await using (var lan = database.Lan())
        {
            await Hold(lan, At(new DateOnly(2026, 12, 1), 10), 2);
        }

        using var host = new FormsHost(database);
        using var response = await host.Get(Path);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

        var slot = root["lan"]!["booked"]![0]!.AsObject();
        Assert.Equal(["startsAt", "endsAt", "kind"], slot.Select(member => member.Key));
        Assert.Equal(["version", "asOf", "lan", "car"], root.Select(member => member.Key));
        Assert.DoesNotContain("\"id\"", root.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("customer", root.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("email", root.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [DbFact]
    public async Task Only_the_blocking_appointments_and_blackouts_from_today_on_are_in_it_with_no_upper_bound()
    {
        // Monday 2026-11-23 06:00 in Chicago, the host's clock: today is 2026-11-23, and with 90 days ahead the last day is 2027-02-21.
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        var today = new DateOnly(2026, 11, 23);
        var yesterday = today.AddDays(-1);
        var last = today.AddDays(90);
        await using (var lan = database.Lan())
        {
            // Out: ended yesterday, or does not hold its time.
            await Hold(lan, At(yesterday, 10), 2);
            await Hold(lan, At(today, 12), 1, status: AppointmentStatus.Cancelled);
            await Hold(lan, At(today, 14), 1, status: AppointmentStatus.Completed);
            await Hold(lan, At(today, 16), 1, status: AppointmentStatus.NoShow);
            await Hold(lan, At(today, 18), 1, status: AppointmentStatus.NeedsReview);

            // In: still running at today's midnight, today, the last day, and the days after the last day. The snapshot is used while
            // the PC is down, after it was made, when the window has moved on: those days are bookable by then.
            await Hold(lan, At(yesterday, 23), 2);
            await Hold(lan, At(today, 10), 1, status: AppointmentStatus.Confirmed);
            await Hold(lan, At(today, 11), 1, status: AppointmentStatus.InProgress);
            await Hold(lan, At(last, 10), 2);
            await Hold(lan, At(last.AddDays(1), 9), 1);
            await Hold(lan, At(last.AddDays(1), 13), 1);
            await Hold(lan, At(last.AddDays(30), 10), 1);

            lan.BlackoutDates.AddRange(
                new BlackoutDate { Date = yesterday, Reason = "x" },
                new BlackoutDate { Date = today, Reason = "x" },
                new BlackoutDate { Date = last, Reason = "x" },
                new BlackoutDate { Date = last.AddDays(1), Reason = "x" },
                new BlackoutDate { Date = last.AddDays(200), Reason = "x" });
            await lan.SaveChangesAsync();
        }

        using var host = new FormsHost(database);
        var (snapshot, _, _) = await Fetch(host);

        var starts = snapshot.Lan.Booked.Select(slot => slot.StartsAt).ToList();
        Assert.Equal(
            [At(yesterday, 23), At(today, 10), At(today, 11), At(last, 10), At(last.AddDays(1), 9), At(last.AddDays(1), 13), At(last.AddDays(30), 10)],
            starts);
        Assert.Equal([today, last, last.AddDays(1), last.AddDays(200)], snapshot.Lan.Blackouts);
    }

    [DbFact]
    public async Task Used_later_while_the_pc_is_down_the_snapshot_answers_for_the_days_that_were_past_the_window_when_it_was_made()
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        var firstOutside = new DateOnly(2027, 2, 22);
        await using (var lan = database.Lan())
        {
            lan.BlackoutDates.Add(new BlackoutDate { Date = firstOutside, Reason = "x" });
            await Hold(lan, At(firstOutside.AddDays(1), 9), 3);
            await lan.SaveChangesAsync();
        }

        using var host = new FormsHost(database);
        var (snapshot, _, _) = await Fetch(host);
        var options = SiteOptions.BookingFor(Site.Lan);

        // Two days later, 2027-02-22 and 2027-02-23 are inside the window. What the live endpoint answers then is what the snapshot gives.
        var later = snapshot.AsOf.AddDays(2);
        host.Time.Set(later);
        var query = "from=2027-02-21&to=2027-02-23&kind=survey";
        using var live = await host.Get($"{Bookings.AvailabilityPath}?{query}");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        var parsed = System.Web.HttpUtility.ParseQueryString(query);
        var offline = Availability.Parse(
            name => parsed.GetValues(name)?.Select(value => (string?)value).ToArray() ?? [],
            BusinessTime.LocalDate(later),
            options).Query!;
        var answer = Availability.Answer(snapshot.Lan.ToBookingRules(later, options.Limits.DaysAhead), offline);

        Assert.Equal(
            JsonNode.Parse(await live.Content.ReadAsStringAsync())!.ToJsonString(),
            JsonNode.Parse(JsonSerializer.Serialize(answer, Web))!.ToJsonString());
        var days = answer.Days.ToDictionary(day => day.Date, day => day.Starts);
        Assert.Empty(days["2027-02-22"]);
        Assert.DoesNotContain("09:00", days["2027-02-23"]);
        Assert.Contains("13:00", days["2027-02-23"]);
    }

    [DbFact]
    public async Task A_day_the_clocks_change_is_bounded_by_chicago_midnights_and_the_window_may_hold_one()
    {
        // 07:00 CDT on Sunday 2027-03-14, the day the clocks go forward (a 23-hour day): midnight is 06:00 UTC.
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        var today = new DateOnly(2027, 3, 14);
        await using (var lan = database.Lan())
        {
            // 22:00 CST on the 13th to midnight exactly: it does not overlap a start of the 14th, so it is out.
            await Hold(lan, At(today.AddDays(-1), 22), 2);

            // The day of the change, and a day in the window after it.
            await Hold(lan, At(today, 10), 1);
            await Hold(lan, At(new DateOnly(2027, 6, 11), 10), 1);
        }

        using var host = new FormsHost(database);
        host.Time.Set(new DateTimeOffset(2027, 3, 14, 12, 0, 0, TimeSpan.Zero));
        var (snapshot, _, _) = await Fetch(host);

        Assert.Equal(
            [At(today, 10), At(new DateOnly(2027, 6, 11), 10)],
            snapshot.Lan.Booked.Select(slot => slot.StartsAt));

        // The bounds are Chicago midnights: this day's is 06:00 UTC (CST) and the next day's 05:00 UTC (CDT), a 23-hour day.
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 6, 0, 0, TimeSpan.Zero), BusinessTime.StartOfDay(today));
        Assert.Equal(new DateTimeOffset(2027, 3, 15, 5, 0, 0, TimeSpan.Zero), BusinessTime.StartOfDay(today.AddDays(1)));
    }

    // ---- parity with the public answers ----

    [DbFact]
    public async Task The_snapshots_availability_is_the_endpoints_for_the_same_data_including_the_edge_of_the_window()
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        var last = new DateOnly(2027, 2, 21);
        await using (var lan = database.Lan())
        {
            // The last day (a Sunday) is open until 23:00, so a 12-hour install may start at 22:00 and run to 10:00 the next
            // morning, where an appointment is: the offline list must leave out what the live one leaves out.
            var sunday = await lan.AvailabilityRules.SingleAsync(rule => rule.DayOfWeek == 0);
            sunday.Opens = new TimeOnly(8, 0);
            sunday.Closes = new TimeOnly(23, 0);
            await Hold(lan, At(last.AddDays(1), 9), 1);
            await Hold(lan, At(new DateOnly(2026, 12, 1), 11), 2);
            await Hold(lan, At(new DateOnly(2026, 12, 3), 8), 12, BookingKinds.WholeHomeInstall);
            lan.BlackoutDates.Add(new BlackoutDate { Date = new DateOnly(2026, 12, 4), Reason = "x" });
            await lan.SaveChangesAsync();
        }

        using var host = new FormsHost(database);
        var (snapshot, _, _) = await Fetch(host);
        var options = SiteOptions.BookingFor(Site.Lan);

        foreach (var query in new[]
        {
            "from=2026-11-23&to=2026-12-23&kind=survey",
            "from=2026-12-01&to=2026-12-05&kind=whole-home-install",
            "from=2027-01-22&to=2027-02-21&kind=drops-only-install&durationMinutes=720",
            "from=2027-02-21&to=2027-02-21&kind=drops-only-install&durationMinutes=720",
            "from=2027-02-21&to=2027-02-21&kind=drops-only-install&durationMinutes=60",
        })
        {
            using var live = await host.Get($"{Bookings.AvailabilityPath}?{query}");
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            var parsed = System.Web.HttpUtility.ParseQueryString(query);
            var offline = Availability.Parse(
                name => parsed.GetValues(name)?.Select(value => (string?)value).ToArray() ?? [],
                BusinessTime.LocalDate(snapshot.AsOf),
                options).Query!;
            var answer = Availability.Answer(snapshot.Lan.ToBookingRules(snapshot.AsOf, options.Limits.DaysAhead), offline);

            Assert.Equal(
                JsonNode.Parse(await live.Content.ReadAsStringAsync())!.ToJsonString(),
                JsonNode.Parse(JsonSerializer.Serialize(answer, Web))!.ToJsonString());
        }
    }

    [DbFact]
    public async Task The_lan_price_book_gives_the_same_pricing_and_calculation_as_the_endpoints_for_the_data_in_the_database()
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        await using (var lan = database.Lan())
        {
            await lan.CatalogItems.Where(item => item.Code == PriceCodes.Cat6).ExecuteUpdateAsync(set => set.SetProperty(item => item.Price, 133.35m));
            await lan.CatalogItems.Where(item => item.Code == PriceCodes.Fiber).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, false));
            await lan.CatalogItems.Where(item => item.Code == PriceCodes.DepositDrops).ExecuteUpdateAsync(set => set.SetProperty(item => item.ThresholdAmount, 250m));
        }

        using var host = new FormsHost(database);
        var (snapshot, _, _) = await Fetch(host);
        var book = snapshot.Lan.ToPriceBook();
        var options = SiteOptions.For(Site.Lan);

        using var pricing = await host.Get("/api/lan/quotes/pricing");
        Assert.Equal(
            JsonNode.Parse(await pricing.Content.ReadAsStringAsync())!.ToJsonString(),
            JsonNode.Parse(JsonSerializer.Serialize(PricingResponse.From(book, options), Web))!.ToJsonString());

        var input = Forms.Calculate();
        input["runs"] = new JsonObject { ["cat6"] = 3, ["coax"] = 1 };
        using var live = await host.Post("/api/lan/quotes/calculate", input);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        var parsed = input.Deserialize<CalculateInput>(Web);
        Assert.True(CalculateValidator.Validate(parsed, options, book).IsValid);
        var selection = DropsOnlySelection.From(parsed!.Runs, parsed.Services, parsed.Centralization, parsed.HasExistingPanel);
        var offline = CalculationResponse.From(QuoteCalculator.Calculate(book, selection));
        Assert.Equal(
            JsonNode.Parse(await live.Content.ReadAsStringAsync())!.ToJsonString(),
            JsonNode.Parse(JsonSerializer.Serialize(offline, Web))!.ToJsonString());

        // The turned-off item is not in the book, so a selection that needs it is refused, as the endpoint refuses it.
        var fiber = Forms.Calculate();
        fiber["runs"] = new JsonObject { ["fiber"] = 1 };
        using var liveFiber = await host.Post("/api/lan/quotes/calculate", fiber);
        Assert.False(CalculateValidator.Validate(fiber.Deserialize<CalculateInput>(Web), options, book).IsValid);
        Assert.Equal(HttpStatusCode.BadRequest, liveFiber.StatusCode);
    }

    [DbFact]
    public async Task The_car_vehicle_prices_give_the_same_calculation_as_the_endpoint_for_listed_turned_off_and_unlisted_vehicles()
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        await VehiclePriceRows.SetRateAsync(database, 62.5m);
        var head = await VehiclePriceRows.ItemAsync(database, 199.99m);
        var harness = await VehiclePriceRows.ItemAsync(database, 12.5m);
        var spent = await VehiclePriceRows.ItemAsync(database, 40m, active: false);
        await VehiclePriceRows.PriceAsync(database, "Honda", "Civic", "car-audio", 2018, 2022, 2.5m, parts: [(head, 1m), (harness, 2m)]);
        await VehiclePriceRows.PriceAsync(database, "Honda", "Civic", "remote-start", 2018, 2022, 1m, active: false);
        await VehiclePriceRows.PriceAsync(database, "Honda", "Civic", "security", 2018, 2022, 0m, parts: [(spent, 1m)]);
        await VehiclePriceRows.PriceAsync(database, "Ford", "F-150", "lighting", 2015, 2020, 3m);

        using var host = new FormsHost(database);
        var (snapshot, _, _) = await Fetch(host);
        var services = CarOptions.Instance.Quote.Services;

        var cases = new (string Make, string Model, int Year, string[] Services, string Equipment)[]
        {
            ("Honda", "Civic", 2020, ["car-audio"], "we-supply"),
            ("honda", "CIVIC", 2018, ["car-audio"], "we-supply"),
            ("Honda", "Civic", 2023, ["car-audio"], "we-supply"),
            ("Honda", "Civic", 2020, ["remote-start"], "we-supply"),
            ("Honda", "Civic", 2020, ["security"], "we-supply"),
            ("Honda", "Civic", 2020, ["car-audio", "remote-start"], "we-supply"),
            ("Honda", "Civic", 2020, ["car-audio"], "customer-supplies"),
            ("Honda", "Civic", 2020, ["car-audio"], "not-sure"),
            ("Ford", "F150", 2016, ["lighting"], "we-supply"),
            ("Toyota", "Camry", 2020, ["car-audio"], "we-supply"),
        };

        var priced = new List<(string, string)>();
        foreach (var (make, model, year, chosen, equipment) in cases)
        {
            var body = new JsonObject
            {
                ["vehicle"] = new JsonObject { ["year"] = year, ["make"] = make, ["model"] = model },
                ["services"] = new JsonArray([.. chosen.Select(service => (JsonNode?)service)]),
                ["equipment"] = equipment,
            };
            using var live = await host.Post("/api/car/quotes/calculate", body);
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            var offline = CarCalculationResponse.From(VehiclePricing.Price(
                year,
                chosen,
                equipment,
                snapshot.Car.EntriesFor(VehicleKey.Normalize(make), VehicleKey.Normalize(model)),
                services,
                snapshot.Car.LaborRate));

            Assert.Equal(
                JsonNode.Parse(await live.Content.ReadAsStringAsync())!.ToJsonString(),
                JsonNode.Parse(JsonSerializer.Serialize(offline, Web))!.ToJsonString());
            if (offline.Priced)
            {
                priced.Add((make, model));
            }
        }

        // The cases that are priced are the listed ones (a spelling of the keys that matches included), so the comparison above is not
        // only of requests.
        Assert.Equal(
            [("Honda", "Civic"), ("honda", "CIVIC"), ("Ford", "F150")],
            priced);

        // Every entry is exported, the turned-off one too, with its keys and no id; parts are by code.
        Assert.Equal(4, snapshot.Car.VehiclePrices.Count);
        Assert.Equal(["civic", "civic", "civic", "f150"], snapshot.Car.VehiclePrices.Select(price => price.ModelKey).Order(StringComparer.Ordinal));
        Assert.Equal(["ford", "honda", "honda", "honda"], snapshot.Car.VehiclePrices.Select(price => price.MakeKey).Order(StringComparer.Ordinal));
        var audio = snapshot.Car.VehiclePrices.Single(price => price.Service == "car-audio");
        Assert.Equal(new[] { head.Code, harness.Code }.Order(StringComparer.Ordinal), audio.Parts.Select(part => part.Code));
        Assert.Contains(snapshot.Car.VehiclePrices, price => !price.IsActive);
        Assert.False(snapshot.Car.VehiclePrices.Single(price => price.Service == "security").Parts.Single().IsActive);
    }

    [DbFact]
    public async Task The_car_install_adjustment_and_the_times_are_exported_as_the_install_length_reads_them()
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        await VehiclePriceRows.SetSettingsAsync(
            database,
            """{"laborRate": 40, "installMinutes": {"car-audio": 90, "remote-start": 7, "security": "x", "lighting": 600}}""");
        var head = await VehiclePriceRows.ItemAsync(database);
        var price = await VehiclePriceRows.PriceAsync(database, "Honda", "Civic", "car-audio", parts: [(head, 1m)]);
        await VehiclePriceRows.AdjustAsync(database, price, -30);

        using var host = new FormsHost(database);
        var (snapshot, _, _) = await Fetch(host);

        var limits = CarOptions.Instance.Limits.Booking;
        var expected = CarInstallLength.BaseMinutes(
            """{"installMinutes": {"car-audio": 90, "remote-start": 7, "security": "x", "lighting": 600}}""",
            CarOptions.Instance.Quote.Services,
            limits.InstallMinutes!);
        Assert.Equal(expected, snapshot.Car.InstallMinutes);
        Assert.Equal(90, snapshot.Car.InstallMinutes!["car-audio"]);
        Assert.Equal(limits.InstallMinutes!.Default, snapshot.Car.InstallMinutes["remote-start"]);
        Assert.Equal(CarOptions.Instance.Quote.Services.Select(service => service.Value), snapshot.Car.InstallMinutes.Keys);
        Assert.Equal(-30, Assert.Single(snapshot.Car.VehiclePrices).InstallMinutesAdjust);
        Assert.Equal(40m, snapshot.Car.LaborRate);

        // The length the snapshot's pieces give is the one Core gives for the same pieces.
        var length = CarInstallLength.For(2020, ["car-audio"], snapshot.Car.InstallMinutes, snapshot.Car.EntriesFor("honda", "civic"), limits);
        Assert.Equal(60, length);
    }

    [DbTheory]
    [InlineData(null, "50")]
    [InlineData("{}", null)]
    [InlineData("""{"laborRate": "50"}""", null)]
    [InlineData("""{"laborRate": 0}""", null)]
    [InlineData("""{"laborRate": -4}""", null)]
    [InlineData("""{"laborRate": 50.123}""", null)]
    [InlineData("""{"laborRate": 99999999999}""", null)]
    [InlineData("""{"laborRate": 50}""", "50")]
    [InlineData("""{"laborRate": 62.5}""", "62.5")]
    public async Task The_labor_rate_is_the_one_copys_reading_and_null_when_missing_or_unusable(string? settings, string? expected)
    {
        await using var owned = await OwnDatabase.Create();
        var database = owned.Database;
        if (settings is not null)
        {
            await VehiclePriceRows.SetSettingsAsync(database, settings);
        }

        using var host = new FormsHost(database);
        var (snapshot, _, _) = await Fetch(host);

        // A null `settings` leaves the row the seed made, which has the rate 50.
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), snapshot.Car.LaborRate);
        Assert.Null(snapshot.Lan.LaborRate);
        // Nothing stored for the times: every service takes the contract's default.
        Assert.All(snapshot.Car.InstallMinutes!.Values, minutes => Assert.Equal(CarOptions.Instance.Limits.Booking.InstallMinutes!.Default, minutes));
    }
}
