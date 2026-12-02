using System.Text.RegularExpressions;

namespace ActionJackson.Core;

// The rules of an invoice that are not the status line: its number, its amounts, its due date. One copy, asked by
// the API for the detail, the list and every write.
public static partial class InvoiceRules
{
    // The longest an invoice may be left unpaid: the due date is at most this many days after the issue date.
    public const int MaxDueDays = 365;

    // The days after today that the admin page offers as a due date when an invoice is sent without one.
    public const int DefaultDueDays = 14;

    public const int MaxNotesLength = 4000;
    public const int MaxReferenceLength = 100;
    public const int MaxNoteLength = 500;

    public const string DueBeforeIssueSentence = "The due date must be on or after the date the invoice is issued.";
    public const string DueTooFarSentence = "The due date must be at most 365 days after the date the invoice is issued.";

    // The shape of a number the route takes: INV-2026-0001, and wider once a year passes 9999 invoices.
    public static bool IsNumber(string? text) => text is not null && NumberShape().IsMatch(text);

    // The year in a document number is the business's (Chicago) year, never the UTC one: 23:30 on 31 December in
    // Chicago is already the next year in UTC.
    public static int NumberYear(DateTimeOffset now) => BusinessTime.LocalDate(now).Year;

    // What is still owed. A payment is never more than the balance, so this is never below 0.
    public static decimal Balance(decimal total, decimal paid) => total - paid;

    // A payment may be recorded on a Sent or Overdue invoice only: a Draft is not yet sent, a Paid one owes nothing and a
    // Cancelled one is void. The detail says so (`canRecordPayment`), and the payment endpoint asks the same rule.
    public static bool CanRecordPayment(InvoiceStatus status) => status is InvoiceStatus.Sent or InvoiceStatus.Overdue;

    // The due date may be set while the invoice is a Draft, Sent or Overdue; a Paid or Cancelled invoice keeps its own.
    public static bool CanEditDueDate(InvoiceStatus status) => status is InvoiceStatus.Draft or InvoiceStatus.Sent or InvoiceStatus.Overdue;

    // Sent or Overdue, something still owed, and the due date is behind Chicago's today.
    public static bool IsPastDue(InvoiceStatus status, decimal balance, DateOnly? dueOn, DateOnly today) =>
        status is InvoiceStatus.Sent or InvoiceStatus.Overdue && balance > 0m && dueOn is { } due && due < today;

    // The refusal sentence for a due date, or null when it is allowed: on or after the date the invoice is (or is
    // about to be) issued, and at most MaxDueDays after it. The caller has already checked the date's range, so the
    // arithmetic here cannot leave the calendar.
    public static string? DueDateRefusal(DateOnly dueOn, DateOnly issuedOn)
    {
        if (dueOn < issuedOn)
        {
            return DueBeforeIssueSentence;
        }

        return dueOn > issuedOn.AddDays(MaxDueDays) ? DueTooFarSentence : null;
    }

    // Exactly one of the payment method names: no other case, no number.
    public static bool TryParseMethod(string? text, out PaymentMethod method)
    {
        foreach (var candidate in Enum.GetValues<PaymentMethod>())
        {
            if (string.Equals(candidate.ToString(), text, StringComparison.Ordinal))
            {
                method = candidate;
                return true;
            }
        }

        method = default;
        return false;
    }

    [GeneratedRegex(@"^INV-[0-9]{4}-[0-9]{4,6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberShape();
}
