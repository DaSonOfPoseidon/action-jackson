using System.Text.Json;
using System.Text.Json.Serialization;

namespace ActionJackson.Core;

public sealed record CarConsultationOptions(IReadOnlyList<Option> InterestedServices);

public sealed record CarQuoteOptions(
    IReadOnlyList<Option> Kinds,
    IReadOnlyList<Option> Services,
    IReadOnlyList<Option> Equipment);

// VehicleYearMin is the oldest model year taken; the newest is next year, from the clock, so it is not stored.
public sealed record CarLimits(
    int VehicleYearMin,
    IntRange Make,
    IntRange Model,
    IntRange Trim,
    IntRange Services,
    int TextLength,
    BookingLimits Booking);

// Every option list of the car site's forms and the limits on them: contracts/car-options.json, embedded in this
// assembly and imported by the car app later. Lan's file has another shape (SiteOptions), so car has its own record.
public sealed record CarOptions(CarConsultationOptions Consultation, CarQuoteOptions Quote, BookingOptions Booking, CarLimits Limits)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly Lazy<CarOptions> Loaded = new(() => Parse(SiteOptions.ReadEmbedded(Site.Car)));

    // Parsed once.
    public static CarOptions Instance => Loaded.Value;

    // What the booking code needs of it.
    public BookingForm BookingForm => new(Booking.Kinds, Quote.Kinds, Limits.Booking);

    // Fails loudly on a missing section or list, an unknown member, an empty or repeated value or a limit that
    // cannot work: a wrong contract must stop startup, not shape what the API accepts.
    public static CarOptions Parse(string json)
    {
        var options = JsonSerializer.Deserialize<CarOptions>(json, JsonOptions)
            ?? throw new InvalidOperationException("The options file is empty");
        if (options.Consultation is null || options.Quote is null || options.Booking is null || options.Limits is null)
        {
            throw new InvalidOperationException("The options file needs consultation, quote, booking and limits");
        }

        SiteOptions.CheckList("consultation.interestedServices", options.Consultation.InterestedServices);
        SiteOptions.CheckList("quote.kinds", options.Quote.Kinds);
        SiteOptions.CheckList("quote.services", options.Quote.Services);
        SiteOptions.CheckList("quote.equipment", options.Quote.Equipment);
        SiteOptions.CheckList("booking.kinds", options.Booking.Kinds);

        var limits = options.Limits;
        if (limits.VehicleYearMin < 1
            || !Sane(limits.Make, 1) || !Sane(limits.Model, 1) || !Sane(limits.Trim, 0)
            || !Sane(limits.Services, 1) || limits.Services.Max > options.Quote.Services.Count
            || limits.TextLength < 1 || limits.Booking is null)
        {
            throw new InvalidOperationException("The options file has incomplete limits");
        }

        var booking = limits.Booking;
        if (booking.DurationMinutes is not { Min: >= 1 } duration || duration.Max < duration.Min
            || booking.DaysAhead < 1 || booking.NotesLength < 1)
        {
            throw new InvalidOperationException("The options file has incomplete booking limits");
        }

        // The install's length: every service's time and the vehicle's adjustment, in whole steps. The booking's own range holds
        // the sum (an install is never shorter than its min or longer than its max, whatever the services add up to).
        if (booking.InstallMinutes is not { Step: >= 1, Min: >= 0 } installMinutes
            || installMinutes.Max < installMinutes.Min
            || !installMinutes.Allows(installMinutes.Default)
            || installMinutes.Min % installMinutes.Step != 0
            || booking.InstallAdjustMinutes is not { Step: >= 1 } adjust
            || adjust.Min > 0 || adjust.Max < 0
            || adjust.Min % adjust.Step != 0 || adjust.Max % adjust.Step != 0)
        {
            throw new InvalidOperationException("The options file has incomplete install time limits");
        }

        return options;
    }

    private static bool Sane(IntRange? range, int least) => range is not null && range.Min >= least && range.Max >= range.Min;
}
