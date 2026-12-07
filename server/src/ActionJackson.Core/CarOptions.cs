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

        return options;
    }

    private static bool Sane(IntRange? range, int least) => range is not null && range.Min >= least && range.Max >= range.Min;
}
