using ActionJackson.Core.Booking;
using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Tests.Booking;

public class CarInstallLengthTests
{
    private static readonly BookingLimits Limits = CarOptions.Instance.Limits.Booking;
    private static readonly IReadOnlyList<Option> Services = CarOptions.Instance.Quote.Services;

    private static IReadOnlyDictionary<string, int> Defaults => CarInstallLength.BaseMinutes(null, Services, Limits.InstallMinutes!);

    private static VehiclePriceEntry Entry(string service, int adjust, int from = 2018, int to = 2022, bool active = true) =>
        new(Guid.NewGuid(), service, from, to, 1m, active, [], adjust);

    [Fact]
    public void The_contract_has_the_install_time_limits()
    {
        Assert.Equal(new BaseMinutesLimit(0, 480, 15, 120), Limits.InstallMinutes);
        Assert.Equal(new StepRange(-240, 240, 15), Limits.InstallAdjustMinutes);
    }

    [Fact]
    public void Nothing_stored_gives_every_contract_service_the_default_in_contract_order()
    {
        var times = Defaults;

        Assert.Equal(Services.Select(service => service.Value), times.Keys);
        Assert.All(times.Values, minutes => Assert.Equal(120, minutes));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"installMinutes\": 5}")]
    [InlineData("{\"installMinutes\": []}")]
    public void Settings_with_no_install_times_give_the_default(string? json)
    {
        Assert.All(CarInstallLength.BaseMinutes(json, Services, Limits.InstallMinutes!).Values, minutes => Assert.Equal(120, minutes));
    }

    [Fact]
    public void A_stored_time_is_used_and_a_service_missing_from_it_takes_the_default()
    {
        var times = CarInstallLength.BaseMinutes("{\"laborRate\": 50, \"installMinutes\": {\"car-audio\": 90, \"security\": 0}}", Services, Limits.InstallMinutes!);

        Assert.Equal(90, times["car-audio"]);
        Assert.Equal(0, times["security"]);
        Assert.Equal(120, times["remote-start"]);
        Assert.Equal(120, times["lighting"]);
    }

    [Theory]
    [InlineData("\"90\"")]
    [InlineData("90.5")]
    [InlineData("-15")]
    [InlineData("100")]
    [InlineData("495")]
    [InlineData("7")]
    [InlineData("99999999999")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("{}")]
    public void A_stored_time_that_is_not_usable_counts_as_the_default(string value)
    {
        var times = CarInstallLength.BaseMinutes($"{{\"installMinutes\": {{\"car-audio\": {value}}}}}", Services, Limits.InstallMinutes!);

        Assert.Equal(120, times["car-audio"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(480)]
    public void The_edges_of_a_usable_time_are_kept(int minutes)
    {
        var times = CarInstallLength.BaseMinutes($"{{\"installMinutes\": {{\"car-audio\": {minutes}}}}}", Services, Limits.InstallMinutes!);

        Assert.Equal(minutes, times["car-audio"]);
    }

    [Theory]
    [InlineData(new[] { 120 }, 120)]
    [InlineData(new[] { 90 }, 120)] // rounded up to the hour
    [InlineData(new[] { 121 }, 180)]
    [InlineData(new[] { 60, 60 }, 120)]
    [InlineData(new[] { 45, 45, 45 }, 180)] // 135 rounded up
    [InlineData(new[] { 0 }, 60)] // below the range's min holds at 60
    [InlineData(new[] { 15 }, 60)]
    [InlineData(new[] { 120, 120, 120, 120 }, 480)]
    [InlineData(new[] { 480, 480 }, 480)] // over the range's max holds at 480
    [InlineData(new[] { 240, 240, 15 }, 480)]
    [InlineData(new[] { 240, 240 }, 480)]
    public void The_length_is_the_sum_rounded_up_to_the_hour_and_held_to_the_range(int[] times, int expected)
    {
        Assert.Equal(expected, CarInstallLength.Minutes(times.Select(time => (time, 0)), Limits.DurationMinutes));
    }

    [Fact]
    public void An_adjustment_adds_and_a_negative_one_takes_away()
    {
        Assert.Equal(180, CarInstallLength.Minutes([(120, 30)], Limits.DurationMinutes));
        Assert.Equal(120, CarInstallLength.Minutes([(120, -15)], Limits.DurationMinutes));
        Assert.Equal(60, CarInstallLength.Minutes([(120, -60)], Limits.DurationMinutes));
    }

    [Fact]
    public void A_negative_adjustment_takes_a_service_down_to_zero_and_no_further()
    {
        // The first service cannot go below 0, so it does not take time off the second: 0 + 120, not 120 - 100 + 120.
        Assert.Equal(120, CarInstallLength.Minutes([(60, -240), (120, 0)], Limits.DurationMinutes));
        Assert.Equal(60, CarInstallLength.Minutes([(60, -240), (0, -240)], Limits.DurationMinutes));
    }

    [Fact]
    public void No_services_is_the_least_the_range_allows()
    {
        Assert.Equal(60, CarInstallLength.Minutes([], Limits.DurationMinutes));
    }

    [Fact]
    public void The_length_of_a_quote_without_entries_is_its_services_default_times_rounded_up()
    {
        Assert.Equal(240, CarInstallLength.For(2020, ["car-audio", "remote-start"], Defaults, [], Limits));
        Assert.Equal(120, CarInstallLength.For(2020, ["car-audio"], Defaults, [], Limits));
    }

    [Fact]
    public void A_service_chosen_twice_counts_once()
    {
        Assert.Equal(120, CarInstallLength.For(2020, ["car-audio", "car-audio"], Defaults, [], Limits));
    }

    [Fact]
    public void The_entry_that_applies_to_the_service_and_year_adjusts_its_service_only()
    {
        var entries = new[] { Entry("car-audio", 60), Entry("remote-start", -60) };

        Assert.Equal(180, CarInstallLength.For(2020, ["car-audio"], Defaults, entries, Limits));
        Assert.Equal(60, CarInstallLength.For(2020, ["remote-start"], Defaults, entries, Limits));

        // 180 + 60 = 240.
        Assert.Equal(240, CarInstallLength.For(2020, ["car-audio", "remote-start"], Defaults, entries, Limits));
        Assert.Equal(120, CarInstallLength.For(2020, ["security"], Defaults, entries, Limits));
    }

    [Theory]
    [InlineData(2017, 120)]
    [InlineData(2018, 180)]
    [InlineData(2022, 180)]
    [InlineData(2023, 120)]
    public void An_entry_adjusts_only_the_years_it_holds(int year, int expected)
    {
        Assert.Equal(expected, CarInstallLength.For(year, ["car-audio"], Defaults, [Entry("car-audio", 60)], Limits));
    }

    [Fact]
    public void A_turned_off_entry_adjusts_nothing_and_two_that_hold_the_year_adjust_nothing()
    {
        Assert.Equal(120, CarInstallLength.For(2020, ["car-audio"], Defaults, [Entry("car-audio", 60, active: false)], Limits));
        Assert.Equal(120, CarInstallLength.For(2020, ["car-audio"], Defaults, [Entry("car-audio", 60), Entry("car-audio", 120, 2019, 2021)], Limits));
    }

    [Fact]
    public void An_entry_that_cannot_be_priced_still_has_its_time()
    {
        // No parts and no rate-able labor: the price would be a request, but the install still takes the adjusted time.
        var entry = new VehiclePriceEntry(Guid.NewGuid(), "car-audio", 2018, 2022, 0m, true, [], 60);

        Assert.Equal(180, CarInstallLength.For(2020, ["car-audio"], Defaults, [entry], Limits));
    }

    [Fact]
    public void A_service_missing_from_the_times_takes_the_default()
    {
        Assert.Equal(120, CarInstallLength.For(2020, ["gone"], new Dictionary<string, int>(), [], Limits));
    }

    [Fact]
    public void The_pick_is_the_one_the_price_uses()
    {
        var entries = new[] { Entry("car-audio", 30) };

        Assert.Same(entries[0], VehiclePricing.Pick(entries, "car-audio", 2020));
        Assert.Null(VehiclePricing.Pick(entries, "car-audio", 2030));
        Assert.Null(VehiclePricing.Pick(entries, "security", 2020));
    }
}
