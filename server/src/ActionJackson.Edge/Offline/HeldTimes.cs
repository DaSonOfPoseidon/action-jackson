using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;

namespace ActionJackson.Edge.Offline;

// The booking rules of a site while the PC is down: the snapshot's rules, blackout dates and held times, plus the times the queue holds
// (QueueStore.HeldTimes: bookings not yet sent, and bookings the API booked that no snapshot has caught up with). The intake of a booking
// and the availability list ask this one function, so the page never offers a time the intake would refuse.
internal static class HeldTimes
{
    public static BookingRules Rules(EdgeSnapshot snapshot, Site site, IReadOnlyList<BookedSlot> held, DateTimeOffset now)
    {
        var data = site == Site.Car ? snapshot.Car : snapshot.Lan;
        var combined = data with { Booked = [.. data.Booked, .. held] };
        return combined.ToBookingRules(now, SiteOptions.BookingFor(site).Limits.DaysAhead);
    }
}
