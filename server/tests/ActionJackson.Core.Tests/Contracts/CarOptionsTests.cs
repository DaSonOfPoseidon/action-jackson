using ActionJackson.Core.Booking;

namespace ActionJackson.Core.Tests.Contracts;

public class CarOptionsTests
{
    private static readonly CarOptions Car = CarOptions.Instance;

    private static string[] Values(IReadOnlyList<Option> list) => [.. list.Select(option => option.Value)];

    [Fact]
    public void The_four_services_are_the_contracts()
    {
        Assert.Equal(["car-audio", "remote-start", "security", "lighting"], Values(Car.Consultation.InterestedServices));
        Assert.Equal(Values(Car.Consultation.InterestedServices), Values(Car.Quote.Services));
        Assert.Equal(["we-supply", "customer-supplies", "not-sure"], Values(Car.Quote.Equipment));
        Assert.Equal("Car audio", Car.Quote.Services.LabelOf("car-audio"));
    }

    [Fact]
    public void The_kinds_constants_match_the_contract()
    {
        Assert.Equal([QuoteKinds.CarInstall], Values(Car.Quote.Kinds));
        Assert.Equal("car-install", QuoteKinds.CarInstall);
        Assert.Equal(BookingKinds.AllCar, Values(Car.Booking.Kinds));
        Assert.Equal(["car-consult", "car-install"], BookingKinds.AllCar);
    }

    [Fact]
    public void The_limits_are_the_contracts()
    {
        Assert.Equal(1950, Car.Limits.VehicleYearMin);
        Assert.Equal(new IntRange(1, 40), Car.Limits.Make);
        Assert.Equal(new IntRange(1, 60), Car.Limits.Model);
        Assert.Equal(new IntRange(0, 60), Car.Limits.Trim);
        Assert.Equal(new IntRange(1, 4), Car.Limits.Services);
        Assert.Equal(2000, Car.Limits.TextLength);
        Assert.Equal(new IntRange(60, 480), Car.Limits.Booking.DurationMinutes);
        Assert.Equal(90, Car.Limits.Booking.DaysAhead);
        Assert.Equal(500, Car.Limits.Booking.NotesLength);
        Assert.Equal(new BaseMinutesLimit(0, 480, 15, 120), Car.Limits.Booking.InstallMinutes);
        Assert.Equal(new StepRange(-240, 240, 15), Car.Limits.Booking.InstallAdjustMinutes);
    }

    [Fact]
    public void It_is_loaded_once_and_the_booking_view_of_each_business_site_is_its_own()
    {
        Assert.Same(CarOptions.Instance, CarOptions.Instance);

        var car = SiteOptions.BookingFor(Site.Car);
        Assert.Equal(["car-consult", "car-install"], Values(car.Kinds));
        Assert.Equal(["car-install"], Values(car.QuoteKinds));
        Assert.Equal(new IntRange(60, 480), car.Limits.DurationMinutes);

        var lan = SiteOptions.BookingFor(Site.Lan);
        Assert.Equal(BookingKinds.All, Values(lan.Kinds));
        Assert.Equal(QuoteKinds.All, Values(lan.QuoteKinds));
        Assert.Equal(new IntRange(60, 720), lan.Limits.DurationMinutes);
    }

    [Theory]
    [InlineData(Site.Main)]
    [InlineData(Site.Dev)]
    public void A_site_without_bookings_has_no_booking_view(Site site)
    {
        Assert.Throws<InvalidOperationException>(() => SiteOptions.BookingFor(site));
    }

    [Fact]
    public void A_file_with_an_unknown_member_or_a_repeated_value_is_refused()
    {
        var json = SiteOptions.ReadEmbedded(Site.Car);

        Assert.ThrowsAny<Exception>(() => CarOptions.Parse(json.Replace("\"limits\"", "\"surprise\": 1, \"limits\"", StringComparison.Ordinal)));
        Assert.Throws<InvalidOperationException>(() => CarOptions.Parse(json.Replace("\"not-sure\"", "\"we-supply\"", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("\"vehicleYearMin\": 1950", "\"vehicleYearMin\": 0")]
    [InlineData("\"make\": { \"min\": 1, \"max\": 40 }", "\"make\": { \"min\": 1, \"max\": 0 }")]
    [InlineData("\"trim\": { \"min\": 0, \"max\": 60 }", "\"trim\": { \"min\": 0, \"max\": -1 }")]
    [InlineData("\"services\": { \"min\": 1, \"max\": 4 }", "\"services\": { \"min\": 1, \"max\": 5 }")]
    [InlineData("\"textLength\": 2000", "\"textLength\": 0")]
    [InlineData("\"daysAhead\": 90", "\"daysAhead\": 0")]
    [InlineData("\"min\": 60, \"max\": 480", "\"min\": 60, \"max\": 59")]
    [InlineData("\"installMinutes\": { \"min\": 0, \"max\": 480, \"step\": 15, \"default\": 120 },", "")]
    [InlineData("\"installAdjustMinutes\": { \"min\": -240, \"max\": 240, \"step\": 15 }", "\"installAdjustMinutes\": null")]
    [InlineData("\"step\": 15, \"default\": 120", "\"step\": 0, \"default\": 120")]
    [InlineData("\"step\": 15, \"default\": 120", "\"step\": 15, \"default\": 100")]
    [InlineData("\"step\": 15, \"default\": 120", "\"step\": 15, \"default\": 600")]
    [InlineData("\"installMinutes\": { \"min\": 0, \"max\": 480", "\"installMinutes\": { \"min\": 0, \"max\": -15")]
    [InlineData("\"min\": -240, \"max\": 240, \"step\": 15", "\"min\": 15, \"max\": 240, \"step\": 15")]
    [InlineData("\"min\": -240, \"max\": 240, \"step\": 15", "\"min\": -240, \"max\": -15, \"step\": 15")]
    [InlineData("\"min\": -240, \"max\": 240, \"step\": 15", "\"min\": -250, \"max\": 240, \"step\": 15")]
    public void Limits_that_cannot_work_are_refused(string from, string to)
    {
        var json = SiteOptions.ReadEmbedded(Site.Car).Replace(from, to, StringComparison.Ordinal);

        Assert.NotEqual(SiteOptions.ReadEmbedded(Site.Car), json);
        Assert.Throws<InvalidOperationException>(() => CarOptions.Parse(json));
    }
}
