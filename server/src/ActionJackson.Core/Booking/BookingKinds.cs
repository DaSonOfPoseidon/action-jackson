namespace ActionJackson.Core.Booking;

// What a customer can book, and how long each takes. The values are the contracts' (booking.kinds in
// contracts/lan-options.json and contracts/car-options.json): a test checks them against them. The lengths are business rules, so they live
// here once, for availability and booking alike.
public static class BookingKinds
{
    public const string Survey = "survey";
    public const string DropsOnlyInstall = "drops-only-install";
    public const string WholeHomeInstall = "whole-home-install";

    // The car site's kinds: a consultation of an hour, and an install whose length comes from its quote (CarInstallLength).
    public const string CarConsult = "car-consult";
    public const string CarInstall = "car-install";

    // Lan's kinds, as its contract lists them.
    public static readonly IReadOnlyList<string> All = [Survey, DropsOnlyInstall, WholeHomeInstall];

    // Car's kinds, as its contract lists them.
    public static readonly IReadOnlyList<string> AllCar = [CarConsult, CarInstall];

    private static readonly TimeSpan SurveyLength = TimeSpan.FromHours(2);
    private static readonly TimeSpan DropsOnlyDefaultLength = TimeSpan.FromHours(2);
    private static readonly TimeSpan WholeHomeLength = TimeSpan.FromHours(12);
    private static readonly TimeSpan CarConsultLength = TimeSpan.FromHours(1);
    private static readonly TimeSpan CarInstallDefaultLength = TimeSpan.FromHours(2);

    // The length of a booking. A drops-only or car install takes the requested minutes rounded up to the hour (two
    // hours when none is requested); the other kinds have a fixed length and ignore the request. The caller
    // checks the requested minutes against the contract's range first.
    public static TimeSpan DurationOf(string kind, int? requestedMinutes) => kind switch
    {
        Survey => SurveyLength,
        WholeHomeInstall => WholeHomeLength,
        DropsOnlyInstall => requestedMinutes is { } minutes
            ? TimeSpan.FromHours(Math.Ceiling(minutes / 60.0))
            : DropsOnlyDefaultLength,
        CarConsult => CarConsultLength,
        CarInstall => requestedMinutes is { } carMinutes
            ? TimeSpan.FromHours(Math.Ceiling(carMinutes / 60.0))
            : CarInstallDefaultLength,
        _ => throw new ArgumentException($"'{kind}' is not a booking kind", nameof(kind)),
    };

    // An availability list takes a length for a drops-only install or a car install (a car booking never does: BodyTakesDuration).
    public static bool TakesDuration(string kind) => kind is DropsOnlyInstall or CarInstall;

    // Whether a booking's body may carry durationMinutes: only a drops-only install. A car install's length comes from its quote
    // (CarInstallLength), so the customer never sends one (the availability list still takes one: TakesDuration).
    public static bool BodyTakesDuration(string kind) => kind is DropsOnlyInstall;

    // The 400 sentence for a durationMinutes in a booking's body that the kind does not take.
    public static string BodyDurationSentence(string kind) =>
        kind == CarInstall ? "The install's length comes from its quote." : NoDurationSentence(kind);

    // The 400 sentence for a duration sent with a kind that takes none. Lan's wording stays as it was.
    public static string NoDurationSentence(string kind) =>
        kind is CarConsult or CarInstall ? "Only an install takes a duration." : "Only a drops-only install takes a duration.";

    // The quote kind an install needs; null when any quote will do (a survey).
    public static string? QuoteKindFor(string kind) => kind switch
    {
        DropsOnlyInstall => QuoteKinds.DropsOnly,
        WholeHomeInstall => QuoteKinds.WholeHome,
        CarInstall => QuoteKinds.CarInstall,
        _ => null,
    };

    // A whole-home install takes the whole day: nothing else starts that Chicago date.
    public static bool BlocksTheDay(string kind) => kind == WholeHomeInstall;

    // A whole-home install starts only when its day opens (the earliest Opens of the weekday's rules), so
    // it has the whole day to run. Every other kind may start on any step of the day.
    public static bool StartsAtOpening(string kind) => kind == WholeHomeInstall;
}
