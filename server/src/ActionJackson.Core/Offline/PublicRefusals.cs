using ActionJackson.Core.Booking;

namespace ActionJackson.Core.Offline;

// The sentences and limits of the refusals a customer's public write can get, once, so the API and the edge (which repeats them when it
// takes a request in while the API is down) say the same thing.
public static class PublicRefusals
{
    // The same email may send another consultation request or quote after this long. A trusted replay skips it for a consultation.
    public static readonly TimeSpan ConsultationCooldown = TimeSpan.FromMinutes(10);

    public const string CooldownMessage = "Please wait 10 minutes between requests.";

    // The same email may book another appointment after this long.
    public static readonly TimeSpan BookingInterval = TimeSpan.FromHours(24);

    public const string BookingIntervalMessage = "You already booked an appointment in the last 24 hours.";

    public const string QuoteBookedMessage = "This quote already has an appointment.";

    public const string TimeTakenMessage = "That time isn't available.";

    // What a booking's time check says, for the start of a booking: Open has no refusal. A past, too-far, blackout or closed start is a
    // validation problem on the date or the time; a clash is a 409.
    public static BookingRefusal? ForTime(SlotCheck check, int daysAhead) => check switch
    {
        SlotCheck.Open => null,
        SlotCheck.Past => BookingRefusal.Invalid("date", "Choose a date and time that are still ahead."),
        SlotCheck.TooFarAhead => BookingRefusal.Invalid("date", $"Appointments can be booked up to {daysAhead} days ahead."),
        SlotCheck.Blackout => BookingRefusal.Invalid("date", "We have no appointments on that date."),
        SlotCheck.Closed => BookingRefusal.Invalid("time", "We have no appointments at that time."),
        SlotCheck.Conflict => BookingRefusal.Conflict(TimeTakenMessage),
        _ => throw new ArgumentOutOfRangeException(nameof(check), check, "unknown slot check"),
    };
}

// A refusal as data: a validation problem (400) on Field when it has one, else a problem document of Status with Message as its detail.
public sealed record BookingRefusal(int Status, string? Field, string Message)
{
    public static BookingRefusal Invalid(string field, string message) => new(400, field, message);

    public static BookingRefusal Conflict(string message) => new(409, null, message);
}
