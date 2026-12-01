namespace ActionJackson.Core;

// The moves an admin may make with an appointment's status. This is the only copy of the rules: the API checks a
// PATCH against it and sends the allowed list with every detail, and the admin page offers exactly that list.
//
// Scheduled to Confirmed to InProgress to Completed is the line. An appointment may jump forward along it, or go
// back one step, and Completed is terminal. A Scheduled or Confirmed one may be Cancelled or marked NoShow, and
// either of those may only be reopened, as Scheduled. Any appointment that holds its time and is not Completed may
// be put in NeedsReview, which lets go of the time; a NeedsReview one is settled as Scheduled, Confirmed or
// Cancelled. A status never moves to itself: saving only notes or a new time is a change the caller decides, not a
// move. Whether a move into a status that holds a time is free of clashes is the booking rules' question.
public static class AppointmentWorkflow
{
    private static readonly AppointmentStatus[] Line =
    [
        AppointmentStatus.Scheduled,
        AppointmentStatus.Confirmed,
        AppointmentStatus.InProgress,
        AppointmentStatus.Completed,
    ];

    // Exactly one of the enum's names: the same spelling the database and the API use. Not a number, and no other case.
    public static bool TryParse(string? text, out AppointmentStatus status)
    {
        foreach (var candidate in Enum.GetValues<AppointmentStatus>())
        {
            if (string.Equals(candidate.ToString(), text, StringComparison.Ordinal))
            {
                status = candidate;
                return true;
            }
        }

        status = default;
        return false;
    }

    // The statuses an appointment in `from` may move to, in enum order.
    public static IReadOnlyList<AppointmentStatus> AllowedFrom(AppointmentStatus from) =>
        Enum.GetValues<AppointmentStatus>().Where(to => IsAllowed(from, to)).ToArray();

    public static bool IsAllowed(AppointmentStatus from, AppointmentStatus to)
    {
        if (from == to || from == AppointmentStatus.Completed)
        {
            return false;
        }

        if (from == AppointmentStatus.NeedsReview)
        {
            return to is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed or AppointmentStatus.Cancelled;
        }

        if (from is AppointmentStatus.Cancelled or AppointmentStatus.NoShow)
        {
            return to == AppointmentStatus.Scheduled;
        }

        // From here the appointment is Scheduled, Confirmed or InProgress.
        if (to == AppointmentStatus.NeedsReview)
        {
            return true;
        }

        if (to is AppointmentStatus.Cancelled or AppointmentStatus.NoShow)
        {
            return from is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed;
        }

        var fromIndex = Array.IndexOf(Line, from);
        var toIndex = Array.IndexOf(Line, to);
        return fromIndex >= 0 && toIndex >= 0 && (toIndex > fromIndex || toIndex == fromIndex - 1);
    }

    // Whether an appointment with this status may be given a new time: it is waiting for its time (Scheduled,
    // Confirmed) or to be settled (NeedsReview). A started, finished, cancelled or missed one keeps its time.
    public static bool CanReschedule(AppointmentStatus status) =>
        status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed or AppointmentStatus.NeedsReview;
}
