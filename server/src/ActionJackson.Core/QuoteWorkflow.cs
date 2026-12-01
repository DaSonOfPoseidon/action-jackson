namespace ActionJackson.Core;

// The moves an admin may make with a quote's status. This is the only copy of the rules: the API checks a PATCH
// against it and sends the allowed list (and whether the lines may be edited) with every detail, and the admin
// page offers exactly that and keeps no rules of its own.
//
// Pending to Reviewed to Approved to Completed is the line. A quote may jump forward along it, or go back one
// step. Completed is terminal. A Pending, Reviewed or Approved quote may be Rejected, and a Rejected one may only
// be reopened, as Pending. A status never moves to itself.
//
// Lines, the discount and the amounts may be changed only while the quote is Pending or Reviewed: an Approved
// quote is what the customer agreed to, and the invoice is made from it.
public static class QuoteWorkflow
{
    private static readonly QuoteStatus[] Line =
    [
        QuoteStatus.Pending,
        QuoteStatus.Reviewed,
        QuoteStatus.Approved,
        QuoteStatus.Completed,
    ];

    // Exactly one of the enum's names: the same spelling the database and the API use. Not a number, and no other case.
    public static bool TryParse(string? text, out QuoteStatus status)
    {
        foreach (var candidate in Enum.GetValues<QuoteStatus>())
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

    // The statuses a quote in `from` may move to, in enum order.
    public static IReadOnlyList<QuoteStatus> AllowedFrom(QuoteStatus from) =>
        Enum.GetValues<QuoteStatus>().Where(to => IsAllowed(from, to)).ToArray();

    public static bool IsAllowed(QuoteStatus from, QuoteStatus to)
    {
        if (from == to || from == QuoteStatus.Completed)
        {
            return false;
        }

        if (from == QuoteStatus.Rejected)
        {
            return to == QuoteStatus.Pending;
        }

        if (to == QuoteStatus.Rejected)
        {
            return true;
        }

        var fromIndex = Array.IndexOf(Line, from);
        var toIndex = Array.IndexOf(Line, to);
        return fromIndex >= 0 && toIndex >= 0 && (toIndex > fromIndex || toIndex == fromIndex - 1);
    }

    // Whether the lines, the discount and the amounts may be replaced.
    public static bool CanEditLines(QuoteStatus status) => status is QuoteStatus.Pending or QuoteStatus.Reviewed;
}
