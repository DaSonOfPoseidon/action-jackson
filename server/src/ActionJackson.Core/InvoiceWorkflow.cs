namespace ActionJackson.Core;

// Why an invoice may not move to the status asked for. The sentence is the answer's: it never repeats client input.
public enum InvoiceMoveRefusal
{
    None,
    NotAllowed,
    PaidByHand,
    NeedsDueDate,
    NotYetDue,
    PastDue,
    HasPayments,
}

// The result of asking whether an invoice may move: Allowed, or the refusal with its sentence.
public readonly record struct InvoiceMove(InvoiceMoveRefusal Refusal, string? Sentence)
{
    public bool Allowed => Refusal == InvoiceMoveRefusal.None;

    public static InvoiceMove Ok { get; } = new(InvoiceMoveRefusal.None, null);
}

// The moves an admin may make with an invoice's status. This is the only copy of the rules: the API checks a PATCH
// against it and sends the allowed list with every detail, and the admin page offers exactly that list and keeps no
// rules of its own. It is pure: it takes the status, the due date, Chicago's today and whether payments exist.
//
// Draft goes to Sent (which needs a due date) or Cancelled. Sent goes to Overdue only once its due date has passed,
// and Overdue goes back to Sent only once the due date is today or later (it was moved). Sent and Overdue may be
// Cancelled only with no payments. **Paid is never chosen by hand**: a payment that settles the balance sets it, and
// taking a payment away from a Paid invoice sets Overdue or Sent by the due date (SettledAfterRemoval). Cancelled is
// final, nothing goes back to Draft, and a status never moves to itself.
public static class InvoiceWorkflow
{
    public const string PaidByHandSentence = "An invoice becomes Paid when its payments cover the total; it can't be set by hand.";
    public const string HasPaymentsSentence = "This invoice has payments. Remove them first.";
    public const string NeedsDueDateSentence = "Choose a due date.";

    // Exactly one of the enum's names: the same spelling the database and the API use. Not a number, and no other case.
    public static bool TryParse(string? text, out InvoiceStatus status)
    {
        foreach (var candidate in Enum.GetValues<InvoiceStatus>())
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

    // Whether `from` may become `to`. dueOn is the due date the invoice would have after the change (the request's,
    // or the stored one).
    public static InvoiceMove Check(InvoiceStatus from, InvoiceStatus to, DateOnly? dueOn, DateOnly today, bool hasPayments)
    {
        if (to == InvoiceStatus.Paid)
        {
            // A Paid invoice may not be "moved" to Paid again either: it is the same refusal.
            return Refuse(InvoiceMoveRefusal.PaidByHand, PaidByHandSentence);
        }

        if (from == to || from is InvoiceStatus.Paid or InvoiceStatus.Cancelled || to == InvoiceStatus.Draft)
        {
            return Refuse(InvoiceMoveRefusal.NotAllowed, $"A {Said(from)} invoice can't move to {Said(to)}.");
        }

        switch (from, to)
        {
            case (InvoiceStatus.Draft, InvoiceStatus.Sent):
                return dueOn is null ? Refuse(InvoiceMoveRefusal.NeedsDueDate, NeedsDueDateSentence) : InvoiceMove.Ok;

            case (InvoiceStatus.Sent, InvoiceStatus.Overdue):
                return dueOn is { } due && due < today
                    ? InvoiceMove.Ok
                    : Refuse(InvoiceMoveRefusal.NotYetDue, "An invoice is overdue only after its due date has passed.");

            case (InvoiceStatus.Overdue, InvoiceStatus.Sent):
                return dueOn is { } moved && moved >= today
                    ? InvoiceMove.Ok
                    : Refuse(InvoiceMoveRefusal.PastDue, "An invoice past its due date can't go back to sent. Move its due date to today or later first.");

            case (_, InvoiceStatus.Cancelled):
                return hasPayments ? Refuse(InvoiceMoveRefusal.HasPayments, HasPaymentsSentence) : InvoiceMove.Ok;

            default:
                return Refuse(InvoiceMoveRefusal.NotAllowed, $"A {Said(from)} invoice can't move to {Said(to)}.");
        }
    }

    // The statuses an invoice in `from` may be moved to, in enum order, as the page offers them. Draft to Sent is
    // always offered (the page asks for the due date when there is none).
    public static IReadOnlyList<InvoiceStatus> AllowedFrom(InvoiceStatus from, DateOnly? dueOn, DateOnly today, bool hasPayments) =>
        Enum.GetValues<InvoiceStatus>()
            .Where(to => from == InvoiceStatus.Draft && to == InvoiceStatus.Sent
                ? true
                : Check(from, to, dueOn, today, hasPayments).Allowed)
            .ToArray();

    // The status of an invoice that was Paid once a payment is removed: Overdue past its due date, else Sent.
    public static InvoiceStatus SettledAfterRemoval(DateOnly? dueOn, DateOnly today) =>
        dueOn is { } due && due < today ? InvoiceStatus.Overdue : InvoiceStatus.Sent;

    private static InvoiceMove Refuse(InvoiceMoveRefusal refusal, string sentence) => new(refusal, sentence);

    // "Sent" as the middle of a sentence says it: "sent".
    private static string Said(InvoiceStatus status) => status.ToString().ToLowerInvariant();
}
