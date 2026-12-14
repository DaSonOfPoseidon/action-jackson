using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Tests.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Offline;

public class EdgeSnapshotTests
{
    private static readonly DateTimeOffset AsOf = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static SiteSnapshot Site(
        IReadOnlyList<SnapshotCatalogItem>? prices = null,
        decimal? laborRate = null,
        IReadOnlyList<SnapshotVehiclePrice>? vehiclePrices = null,
        IReadOnlyDictionary<string, int>? installMinutes = null,
        string kind = BookingKinds.Survey)
    {
        var start = BusinessTime.ToInstant(new DateOnly(2026, 11, 24), new TimeOnly(11, 0));
        return new SiteSnapshot(
            [new OpeningRule(2, new TimeOnly(8, 0), new TimeOnly(18, 0), 60)],
            [new DateOnly(2026, 12, 25)],
            [new BookedSlot(start, start.AddHours(2), kind)],
            prices ?? [],
            laborRate,
            vehiclePrices ?? [],
            installMinutes);
    }

    private static EdgeSnapshot Sample() =>
        new(
            EdgeSnapshot.CurrentVersion,
            AsOf,
            Site(SnapshotCatalogItem.Of(PriceBooks.Seeded())),
            Site(
                laborRate: 62.5m,
                vehiclePrices: [CivicPrice()],
                installMinutes: new Dictionary<string, int> { ["car-audio"] = 90, ["remote-start"] = 120 },
                kind: BookingKinds.CarConsult));

    private static SnapshotVehiclePrice CivicPrice(bool active = true, bool partActive = true) =>
        new(
            "honda",
            "civic",
            "car-audio",
            2018,
            2022,
            2.5m,
            active,
            30,
            [new SnapshotVehiclePart("HEAD-UNIT", "Head unit", "Parts", "each", 199.99m, CatalogUnitType.PerUnit, partActive, 1m)]);

    private static JsonObject Json(EdgeSnapshot snapshot) => JsonNode.Parse(snapshot.ToJson())!.AsObject();

    private static void AssertRefused(string json) => Assert.ThrowsAny<EdgeSnapshotException>(() => EdgeSnapshot.Read(json));

    [Fact]
    public void A_snapshot_survives_a_round_trip_unchanged()
    {
        var json = Sample().ToJson();

        var read = EdgeSnapshot.Read(json);

        Assert.Equal(json, read.ToJson());
        Assert.Equal(1, read.Version);
        Assert.Equal(AsOf, read.AsOf);
        Assert.Equal(62.5m, read.Car.LaborRate);
        Assert.Null(read.Lan.LaborRate);
        Assert.Null(read.Lan.InstallMinutes);
        Assert.Equal(90, read.Car.InstallMinutes!["car-audio"]);
    }

    [Fact]
    public void The_text_has_exactly_the_members_of_the_contract_and_no_ids_or_customer_data()
    {
        var root = Json(Sample());

        Assert.Equal(["version", "asOf", "lan", "car"], root.Select(member => member.Key));
        var lan = root["lan"]!.AsObject();
        Assert.Equal(
            ["rules", "blackouts", "booked", "priceBook", "laborRate", "vehiclePrices", "installMinutes"],
            lan.Select(member => member.Key));
        Assert.Equal(["startsAt", "endsAt", "kind"], lan["booked"]![0]!.AsObject().Select(member => member.Key));
        Assert.Equal(["code", "name", "price", "thresholdAmount"], lan["priceBook"]![0]!.AsObject().Select(member => member.Key));
        Assert.Equal(["dayOfWeek", "opens", "closes", "slotMinutes"], lan["rules"]![0]!.AsObject().Select(member => member.Key));
        var price = root["car"]!["vehiclePrices"]![0]!.AsObject();
        Assert.Equal(
            ["makeKey", "modelKey", "service", "yearFrom", "yearTo", "laborHours", "isActive", "installMinutesAdjust", "parts"],
            price.Select(member => member.Key));
        Assert.Equal(
            ["code", "name", "category", "unitLabel", "price", "unitType", "isActive", "quantity"],
            price["parts"]![0]!.AsObject().Select(member => member.Key));
        Assert.DoesNotContain("\"id\"", Sample().ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Dates_times_money_and_enums_have_a_plain_text_form()
    {
        var json = Sample().ToJson();

        Assert.Contains("\"opens\":\"08:00:00\"", json);
        Assert.Contains("\"blackouts\":[\"2026-12-25\"]", json);
        Assert.Contains("\"laborRate\":62.5", json);
        Assert.Contains("\"unitType\":\"PerUnit\"", json);
        Assert.Contains("\"priceBook\":[", json);
    }

    [Fact]
    public void Another_version_is_refused()
    {
        var root = Json(Sample());
        root["version"] = 2;

        AssertRefused(root.ToJsonString());
        root["version"] = 0;
        AssertRefused(root.ToJsonString());
    }

    [Theory]
    [InlineData("lan")]
    [InlineData("car")]
    [InlineData("version")]
    [InlineData("asOf")]
    public void A_missing_member_at_the_top_is_refused(string member)
    {
        var root = Json(Sample());
        root.Remove(member);

        AssertRefused(root.ToJsonString());
    }

    [Theory]
    [InlineData("rules")]
    [InlineData("blackouts")]
    [InlineData("booked")]
    [InlineData("priceBook")]
    [InlineData("laborRate")]
    [InlineData("vehiclePrices")]
    [InlineData("installMinutes")]
    public void A_missing_member_of_a_site_is_refused(string member)
    {
        var root = Json(Sample());
        root["car"]!.AsObject().Remove(member);

        AssertRefused(root.ToJsonString());
    }

    [Theory]
    [InlineData("lan")]
    [InlineData("rules")]
    [InlineData("blackouts")]
    [InlineData("booked")]
    [InlineData("priceBook")]
    [InlineData("vehiclePrices")]
    public void A_null_where_the_type_says_none_is_refused(string member)
    {
        var root = Json(Sample());
        if (member == "lan")
        {
            root["lan"] = null;
        }
        else
        {
            root["lan"]![member] = null;
        }

        AssertRefused(root.ToJsonString());
    }

    [Fact]
    public void A_null_item_in_a_list_is_refused()
    {
        var root = Json(Sample());
        root["lan"]!["booked"]!.AsArray().Add(null);

        AssertRefused(root.ToJsonString());
    }

    [Fact]
    public void An_unknown_member_is_refused_wherever_it_is()
    {
        var atRoot = Json(Sample());
        atRoot["extra"] = 1;
        var inSite = Json(Sample());
        inSite["lan"]!["customers"] = new JsonArray();
        var inSlot = Json(Sample());
        inSlot["lan"]!["booked"]![0]!["email"] = "a@example.test";
        var inPart = Json(Sample());
        inPart["car"]!["vehiclePrices"]![0]!["parts"]![0]!["id"] = Guid.NewGuid();

        foreach (var json in new[] { atRoot, inSite, inSlot, inPart })
        {
            AssertRefused(json.ToJsonString());
        }
    }

    [Fact]
    public void A_member_given_twice_is_refused_because_the_last_would_silently_win()
    {
        var json = Sample().ToJson();
        var versionTwice = json.Replace("\"version\":1", "\"version\":2,\"version\":1", StringComparison.Ordinal);
        var bookedTwice = json.Replace("\"booked\":[", "\"booked\":[],\"booked\":[", StringComparison.Ordinal);
        var timesTwice = json.Replace("\"car-audio\":90", "\"car-audio\":90,\"car-audio\":60", StringComparison.Ordinal);

        Assert.NotEqual(json, versionTwice);
        Assert.NotEqual(json, bookedTwice);
        Assert.NotEqual(json, timesTwice);
        foreach (var text in new[] { versionTwice, bookedTwice, timesTwice })
        {
            AssertRefused(text);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("{\"version\":1")]
    [InlineData("not json")]
    [InlineData("{}")]
    public void Malformed_or_empty_text_is_refused(string text) => AssertRefused(text);

    [Fact]
    public void A_member_in_the_wrong_case_a_number_in_a_string_or_an_enum_number_is_refused()
    {
        var upper = Sample().ToJson().Replace("\"version\"", "\"Version\"", StringComparison.Ordinal);
        var textVersion = Sample().ToJson().Replace("\"version\":1", "\"version\":\"1\"", StringComparison.Ordinal);
        var enumNumber = Sample().ToJson().Replace("\"unitType\":\"PerUnit\"", "\"unitType\":2", StringComparison.Ordinal);
        var enumName = Sample().ToJson().Replace("\"unitType\":\"PerUnit\"", "\"unitType\":\"Nonsense\"", StringComparison.Ordinal);
        var enumLower = Sample().ToJson().Replace("\"unitType\":\"PerUnit\"", "\"unitType\":\"perUnit\"", StringComparison.Ordinal);
        var enumUpper = Sample().ToJson().Replace("\"unitType\":\"PerUnit\"", "\"unitType\":\"PERUNIT\"", StringComparison.Ordinal);
        var enumNumberText = Sample().ToJson().Replace("\"unitType\":\"PerUnit\"", "\"unitType\":\"2\"", StringComparison.Ordinal);
        var enumNull = Sample().ToJson().Replace("\"unitType\":\"PerUnit\"", "\"unitType\":null", StringComparison.Ordinal);

        foreach (var json in new[] { upper, textVersion, enumNumber, enumName, enumLower, enumUpper, enumNumberText, enumNull })
        {
            AssertRefused(json);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("50.123")]
    [InlineData("99999999999")]
    public void An_unusable_labor_rate_is_refused(string rate)
    {
        var json = Sample().ToJson().Replace("\"laborRate\":62.5", $"\"laborRate\":{rate}", StringComparison.Ordinal);

        AssertRefused(json);
    }

    // Each of these is a value the admin's validators would never have saved. The snapshot reader refuses it by throwing, and says
    // nothing of the value.
    private static void AssertValueRefused(Action<JsonObject> change, string leak = "")
    {
        var root = Json(Sample());
        change(root);
        var json = root.ToJsonString();

        var error = Assert.Throws<EdgeSnapshotException>(() => EdgeSnapshot.Read(json));
        if (leak.Length > 0)
        {
            Assert.DoesNotContain(leak, error.Message, StringComparison.Ordinal);
        }
    }

    // The database has no check on an appointment's kind, so a row of a kind that a later contract dropped can be stored. It still holds
    // its time, and BookingRules treats it as it does on the API (only whole-home-install blocks a day), so it is kept, not refused.
    [Fact]
    public void A_booked_kind_the_contract_no_longer_lists_is_read_and_still_holds_its_time()
    {
        foreach (var kind in new[] { "haircut", BookingKinds.CarInstall, "Survey", string.Empty })
        {
            var root = Json(Sample());
            root["lan"]!["booked"]![0]!["kind"] = kind;
            var read = EdgeSnapshot.Read(root.ToJsonString());

            Assert.Equal(kind, Assert.Single(read.Lan.Booked).Kind);
            Assert.Equal(Sample().Lan.Booked[0].StartsAt, read.Lan.Booked[0].StartsAt);
        }
    }

    [Fact]
    public void A_held_time_that_does_not_end_after_it_starts_is_refused()
    {
        AssertValueRefused(root => root["lan"]!["booked"]![0]!["endsAt"] = root["lan"]!["booked"]![0]!["startsAt"]!.DeepClone());
        AssertValueRefused(root => root["car"]!["booked"]![0]!["endsAt"] = "2000-01-01T00:00:00+00:00");
    }

    [Fact]
    public void A_rule_with_a_day_outside_0_to_6_is_refused()
    {
        AssertValueRefused(root => root["lan"]!["rules"]![0]!["dayOfWeek"] = 7);
        AssertValueRefused(root => root["car"]!["rules"]![0]!["dayOfWeek"] = -1);
    }

    [Fact]
    public void Two_rules_for_one_weekday_are_refused()
    {
        AssertValueRefused(root => root["lan"]!["rules"]!.AsArray().Add(root["lan"]!["rules"]![0]!.DeepClone()));
    }

    [Fact]
    public void A_rule_that_does_not_close_after_it_opens_is_refused()
    {
        AssertValueRefused(root => root["lan"]!["rules"]![0]!["closes"] = "08:00:00");
        AssertValueRefused(root => root["lan"]!["rules"]![0]!["closes"] = "07:00:00");
    }

    [Theory]
    [InlineData(14)]
    [InlineData(0)]
    [InlineData(-60)]
    [InlineData(241)]
    public void A_rule_with_a_step_outside_the_admins_range_is_refused(int minutes)
    {
        AssertValueRefused(root => root["lan"]!["rules"]![0]!["slotMinutes"] = minutes);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(240)]
    public void The_ends_of_the_admins_step_range_are_read(int minutes)
    {
        var root = Json(Sample());
        root["lan"]!["rules"]![0]!["slotMinutes"] = minutes;

        Assert.Equal(minutes, EdgeSnapshot.Read(root.ToJsonString()).Lan.Rules[0].SlotMinutes);
    }

    [Fact]
    public void A_price_book_price_or_threshold_below_0_or_above_the_most_money_is_refused()
    {
        AssertValueRefused(root => root["lan"]!["priceBook"]![0]!["price"] = -0.01m);
        AssertValueRefused(root => root["lan"]!["priceBook"]![0]!["price"] = CatalogRules.MaxMoney + 0.01m);
        AssertValueRefused(root => root["lan"]!["priceBook"]![0]!["thresholdAmount"] = -1m);
        AssertValueRefused(root => root["lan"]!["priceBook"]![0]!["thresholdAmount"] = CatalogRules.MaxMoney + 0.01m);

        var edge = Json(Sample());
        edge["lan"]!["priceBook"]![0]!["price"] = CatalogRules.MaxMoney;
        edge["lan"]!["priceBook"]![1]!["price"] = 0m;
        Assert.NotNull(EdgeSnapshot.Read(edge.ToJsonString()));
    }

    [Fact]
    public void A_vehicle_price_with_years_outside_the_admins_range_is_refused()
    {
        var oldest = CarOptions.Instance.Limits.VehicleYearMin;
        AssertValueRefused(root => root["car"]!["vehiclePrices"]![0]!["yearFrom"] = oldest - 1);
        AssertValueRefused(root => root["car"]!["vehiclePrices"]![0]!["yearTo"] = BusinessTime.NewestModelYear(AsOf) + 1);
        AssertValueRefused(root =>
        {
            root["car"]!["vehiclePrices"]![0]!["yearFrom"] = 2022;
            root["car"]!["vehiclePrices"]![0]!["yearTo"] = 2021;
        });

        var edge = Json(Sample());
        edge["car"]!["vehiclePrices"]![0]!["yearFrom"] = oldest;
        edge["car"]!["vehiclePrices"]![0]!["yearTo"] = BusinessTime.NewestModelYear(AsOf);
        Assert.NotNull(EdgeSnapshot.Read(edge.ToJsonString()));
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("10000")]
    [InlineData("1.234")]
    public void A_vehicle_price_with_labor_hours_outside_the_admins_range_is_refused(string hours)
    {
        AssertValueRefused(root => root["car"]!["vehiclePrices"]![0]!["laborHours"] = JsonNode.Parse(hours));
    }

    [Theory]
    [InlineData(-255)]
    [InlineData(255)]
    [InlineData(7)]
    public void A_vehicle_price_with_an_install_adjustment_the_admin_would_not_allow_is_refused(int minutes)
    {
        AssertValueRefused(root => root["car"]!["vehiclePrices"]![0]!["installMinutesAdjust"] = minutes);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("10000")]
    [InlineData("1.005")]
    public void A_vehicle_part_with_a_quantity_outside_the_admins_range_is_refused(string quantity)
    {
        AssertValueRefused(root => root["car"]!["vehiclePrices"]![0]!["parts"]![0]!["quantity"] = JsonNode.Parse(quantity));
    }

    [Fact]
    public void A_vehicle_part_priced_below_0_or_above_the_most_money_is_refused()
    {
        AssertValueRefused(root => root["car"]!["vehiclePrices"]![0]!["parts"]![0]!["price"] = -1m);
        AssertValueRefused(root => root["car"]!["vehiclePrices"]![0]!["parts"]![0]!["price"] = CatalogRules.MaxMoney + 0.01m);

        var edge = Json(Sample());
        edge["car"]!["vehiclePrices"]![0]!["parts"]![0]!["price"] = CatalogRules.MaxMoney;
        Assert.NotNull(EdgeSnapshot.Read(edge.ToJsonString()));
    }

    // The API exports every row, and the admin keeps a row for a service a later contract dropped (an inactive one too). The edge must
    // still read the snapshot (a refused snapshot is no offline answer for either site); the row never prices or matches, so a car quote
    // for that vehicle is the request it would be with no entry.
    [Theory]
    [InlineData("roof-rack")]
    [InlineData("Car-Audio")]
    [InlineData("")]
    public void A_vehicle_price_for_a_service_the_contract_does_not_list_is_read_and_never_matches(string service)
    {
        var root = Json(Sample());
        var prices = root["car"]!["vehiclePrices"]!.AsArray();
        var stray = prices[0]!.DeepClone();
        stray["service"] = service;
        stray["isActive"] = false;
        // Such a row was stored under another contract, so the rest of it is not held to this one's limits either.
        stray["yearFrom"] = 1900;
        prices.Add(stray);

        var read = EdgeSnapshot.Read(root.ToJsonString());

        Assert.Equal(2, read.Car.VehiclePrices.Count);
        var entries = read.Car.EntriesFor("honda", "civic");
        Assert.Equal("car-audio", Assert.Single(entries).Service);
        Assert.DoesNotContain(entries, entry => entry.Service == service);
    }

    [Fact]
    public void A_vehicle_price_that_only_a_dropped_service_has_is_a_request_offline()
    {
        var root = Json(Sample());
        root["car"]!["vehiclePrices"]![0]!["service"] = "roof-rack";
        var read = EdgeSnapshot.Read(root.ToJsonString());

        var services = CarOptions.Instance.Quote.Services;
        var result = VehiclePricing.Price(2020, ["car-audio"], "we-supply", read.Car.EntriesFor("honda", "civic"), services, read.Car.LaborRate);

        Assert.False(result.Priced);
    }

    [Fact]
    public void A_vehicle_price_with_more_parts_than_the_admin_allows_is_refused()
    {
        AssertValueRefused(root =>
        {
            var parts = root["car"]!["vehiclePrices"]![0]!["parts"]!.AsArray();
            for (var i = 0; i <= VehiclePriceRules.MaxParts; i++)
            {
                parts.Add(parts[0]!.DeepClone());
            }
        });
    }

    [Fact]
    public void An_install_time_outside_its_limits_is_refused_and_one_for_a_service_the_contract_does_not_list_is_ignored()
    {
        // The API and the edge are deployed apart, so the API's contract may name a service this one does not. Nothing here can ask
        // for that service's time (a car quote's services come from this contract), so it is skipped, not a reason to refuse the rest.
        var stray = Json(Sample());
        stray["car"]!["installMinutes"]!["roof-rack"] = 60;
        var read = EdgeSnapshot.Read(stray.ToJsonString());
        Assert.Equal(90, read.Car.InstallMinutes!["car-audio"]);

        AssertValueRefused(root => root["car"]!["installMinutes"]!["car-audio"] = 485);
        AssertValueRefused(root => root["car"]!["installMinutes"]!["car-audio"] = -15);
        AssertValueRefused(root => root["car"]!["installMinutes"]!["car-audio"] = 100);

        var edge = Json(Sample());
        edge["car"]!["installMinutes"]!["car-audio"] = 0;
        edge["car"]!["installMinutes"]!["remote-start"] = 480;
        Assert.NotNull(EdgeSnapshot.Read(edge.ToJsonString()));
    }

    [Fact]
    public void Lan_with_vehicle_prices_or_install_times_and_car_with_a_price_book_are_refused()
    {
        AssertValueRefused(root => root["lan"]!["vehiclePrices"] = root["car"]!["vehiclePrices"]!.DeepClone());
        AssertValueRefused(root => root["lan"]!["installMinutes"] = new JsonObject { ["car-audio"] = 60 });
        AssertValueRefused(root => root["car"]!["priceBook"] = root["lan"]!["priceBook"]!.DeepClone());
    }

    [Theory]
    [InlineData("2026-11-23T12:00:00")]
    [InlineData("2026-11-23T12:00:00.123")]
    [InlineData("2026-11-23")]
    [InlineData("2026-11-23T12:00:00+0000")]
    [InlineData("2026-11-23T12:00:00+00")]
    [InlineData("2026-11-23 12:00:00")]
    [InlineData("")]
    [InlineData("not a time")]
    public void An_as_of_with_no_explicit_offset_is_refused(string asOf)
    {
        AssertValueRefused(root => root["asOf"] = asOf);
    }

    [Fact]
    public void An_as_of_that_is_not_text_is_refused()
    {
        AssertValueRefused(root => root["asOf"] = 1_700_000_000);
    }

    [Theory]
    [InlineData("2026-11-23T12:00:00Z")]
    [InlineData("2026-11-23T12:00:00+00:00")]
    [InlineData("2026-11-23T06:00:00-06:00")]
    [InlineData("2026-11-23T12:00:00.1234567+00:00")]
    public void An_as_of_with_an_offset_is_read_as_that_instant(string asOf)
    {
        var root = Json(Sample());
        root["asOf"] = asOf;

        var expected = DateTimeOffset.Parse(asOf, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected.UtcDateTime, EdgeSnapshot.Read(root.ToJsonString()).AsOf.UtcDateTime);
    }

    [Fact]
    public void The_price_book_is_built_back_by_the_one_price_book_and_prices_like_the_original()
    {
        var original = PriceBooks.Seeded(prices => prices[PriceCodes.Cat6] = 133.35m, PriceCodes.LooseTermination);
        var site = Site(SnapshotCatalogItem.Of(original));

        var rebuilt = EdgeSnapshot.Read(new EdgeSnapshot(1, AsOf, site, Site(kind: BookingKinds.CarConsult)).ToJson()).Lan.ToPriceBook();

        Assert.Equal(original.Entries.Count, rebuilt.Entries.Count);
        foreach (var entry in original.Entries)
        {
            var again = rebuilt.Find(entry.Code)!;
            Assert.Equal(entry.Price, again.Price);
            Assert.Equal(entry.Name, again.Name);
            Assert.Equal(entry.ThresholdAmount, again.ThresholdAmount);
        }

        Assert.False(rebuilt.Has(PriceCodes.LooseTermination));
        Assert.NotNull(rebuilt.DropsDeposit);
        Assert.Equal(original.DropsDeposit!.Threshold, rebuilt.DropsDeposit!.Threshold);
    }

    [Fact]
    public void The_items_of_a_book_are_listed_by_code_so_the_same_book_is_the_same_text()
    {
        var codes = SnapshotCatalogItem.Of(PriceBooks.Seeded()).Select(item => item.Code).ToList();

        Assert.Equal(codes.Order(StringComparer.Ordinal), codes);
        Assert.Equal(PriceCodes.All.Count, codes.Count);
    }

    [Fact]
    public void A_deposit_threshold_survives_the_round_trip()
    {
        var site = Site(SnapshotCatalogItem.Of(PriceBooks.Seeded()));
        var read = EdgeSnapshot.Read(new EdgeSnapshot(1, AsOf, site, Site(kind: BookingKinds.CarConsult)).ToJson());

        var deposit = read.Lan.ToPriceBook().DropsDeposit!;

        Assert.Equal(100m, deposit.Threshold);
        Assert.Equal(20m, deposit.Amount);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Vehicle_entries_price_the_same_before_and_after_the_round_trip(bool active, bool partActive)
    {
        var services = CarOptions.Instance.Quote.Services;
        var snapshot = new EdgeSnapshot(1, AsOf, Site(), Site(laborRate: 62.5m, vehiclePrices: [CivicPrice(active, partActive)], kind: BookingKinds.CarConsult));
        var read = EdgeSnapshot.Read(snapshot.ToJson());

        var direct = VehiclePricing.Price(2020, ["car-audio"], "we-supply", snapshot.Car.EntriesFor("honda", "civic"), services, 62.5m);
        var viaText = VehiclePricing.Price(2020, ["car-audio"], "we-supply", read.Car.EntriesFor("honda", "civic"), services, read.Car.LaborRate);

        Assert.Equal(active && partActive, viaText.Priced);
        Assert.Equal(CarCalculationResponse.From(direct), CarCalculationResponse.From(viaText), new ResponseComparer());
        if (viaText.Priced)
        {
            // 199.99 for the head unit and 2.5 hours at 62.50.
            Assert.Equal(356.24m, viaText.Calculation!.Total);
        }
    }

    [Fact]
    public void Entries_are_found_by_the_keys_of_the_make_and_model_and_carry_the_install_adjustment()
    {
        var site = Site(vehiclePrices: [CivicPrice()]);

        Assert.Single(site.EntriesFor("honda", "civic"));
        Assert.Equal(30, site.EntriesFor("honda", "civic")[0].InstallMinutesAdjust);
        Assert.Empty(site.EntriesFor("honda", "accord"));
        Assert.Empty(site.EntriesFor("Honda", "civic"));
        Assert.Empty(site.EntriesFor(string.Empty, string.Empty));
    }

    [Fact]
    public void The_booking_rules_built_from_a_site_answer_like_rules_built_by_hand()
    {
        var site = Site();
        var query = Availability.Parse(
            name => name switch { "from" => ["2026-11-24"], "to" => ["2026-11-24"], "kind" => [BookingKinds.Survey], _ => [] },
            new DateOnly(2026, 11, 23),
            SiteOptions.BookingFor(Core.Site.Lan)).Query!;

        var answer = Availability.Answer(site.ToBookingRules(AsOf, 90), query);

        // Tuesday 2026-11-24 is open 08:00 to 18:00 and the two-hour survey at 11:00 holds 11:00 to 13:00.
        Assert.Equal(["08:00", "09:00", "13:00", "14:00", "15:00", "16:00", "17:00", "18:00"], answer.Days.Single().Starts);
    }

    // The answers are records with lists, which have no value equality: compare their JSON.
    private sealed class ResponseComparer : IEqualityComparer<CarCalculationResponse>
    {
        public bool Equals(CarCalculationResponse? x, CarCalculationResponse? y) =>
            JsonSerializer.Serialize(x) == JsonSerializer.Serialize(y);

        public int GetHashCode(CarCalculationResponse obj) => JsonSerializer.Serialize(obj).GetHashCode(StringComparison.Ordinal);
    }
}
