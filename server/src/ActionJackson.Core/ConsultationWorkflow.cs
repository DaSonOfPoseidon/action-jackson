namespace ActionJackson.Core;

// The moves an admin may make with a consultation request's status. This is the only copy of the rules: the
// API checks a PATCH against it and sends the allowed list with every detail, and the admin page offers exactly
// that list and keeps no rules of its own.
//
// New to Contacted to ConsultationScheduled to Quoted to Booked to Completed is the line. A request may jump
// forward along it, or go back one step. Completed is terminal. Any request that is not Completed may be Closed,
// and a Closed one may only be reopened, as New. A status never moves to itself: saving only notes is a change
// of the notes, which the caller decides, not a move.
public static class ConsultationWorkflow
{
    private static readonly ConsultationStatus[] Line =
    [
        ConsultationStatus.New,
        ConsultationStatus.Contacted,
        ConsultationStatus.ConsultationScheduled,
        ConsultationStatus.Quoted,
        ConsultationStatus.Booked,
        ConsultationStatus.Completed,
    ];

    // Exactly one of the enum's names: the same spelling the database and the API use. Not a number, and no other case.
    public static bool TryParse(string? text, out ConsultationStatus status)
    {
        foreach (var candidate in Enum.GetValues<ConsultationStatus>())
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

    // The statuses a request in `from` may move to, in enum order.
    public static IReadOnlyList<ConsultationStatus> AllowedFrom(ConsultationStatus from) =>
        Enum.GetValues<ConsultationStatus>().Where(to => IsAllowed(from, to)).ToArray();

    public static bool IsAllowed(ConsultationStatus from, ConsultationStatus to)
    {
        if (from == to || from == ConsultationStatus.Completed)
        {
            return false;
        }

        if (from == ConsultationStatus.Closed)
        {
            return to == ConsultationStatus.New;
        }

        if (to == ConsultationStatus.Closed)
        {
            return true;
        }

        var fromIndex = Array.IndexOf(Line, from);
        var toIndex = Array.IndexOf(Line, to);
        return fromIndex >= 0 && toIndex >= 0 && (toIndex > fromIndex || toIndex == fromIndex - 1);
    }
}
