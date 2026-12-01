using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Validation;

// Where a page of the admin's invoice list stops: the newest-first order is (created at, site, invoice number), so the
// cursor holds those three. See ListCursor for the text, which the consultation and quote lists share.
public sealed record InvoiceCursor(DateTimeOffset CreatedAt, Site Site, string InvoiceNumber)
{
    public string Encode() => ListCursor.Encode(CreatedAt, Site, InvoiceNumber);

    public static bool TryDecode(string? text, out InvoiceCursor? cursor)
    {
        cursor = null;
        if (!ListCursor.TryDecode(text, out var createdAt, out var site, out var number, CursorNumber.Invoice))
        {
            return false;
        }

        cursor = new InvoiceCursor(createdAt, site, number);
        return true;
    }
}

// The checked parameters of GET /api/admin/invoices.
public sealed record InvoiceListQuery(Site? Site, InvoiceStatus? Status, string? Search, int Limit, InvoiceCursor? Before);

public static class InvoiceListQueryValidator
{
    public const int DefaultLimit = ListParameters.DefaultLimit;
    public const int MaxLimit = ListParameters.MaxLimit;

    // Every argument is the raw query-string text, or null when the parameter is absent. A parameter that is
    // blank counts as absent. The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(
        string? site,
        string? status,
        string? q,
        string? limit,
        string? before,
        out InvoiceListQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        var parsedSite = ListParameters.ParseSite(errors, site);

        InvoiceStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (InvoiceWorkflow.TryParse(status, out var found))
            {
                parsedStatus = found;
            }
            else
            {
                errors.Add("status", "Choose a status from the list.");
            }
        }

        var search = ListParameters.ParseSearch(errors, q);
        var parsedLimit = ListParameters.ParseLimit(errors, limit);

        InvoiceCursor? cursor = null;
        if (!string.IsNullOrWhiteSpace(before) && !InvoiceCursor.TryDecode(before, out cursor))
        {
            errors.Add("before", "The cursor is not valid.");
        }

        if (errors.IsValid)
        {
            query = new InvoiceListQuery(parsedSite, parsedStatus, search, parsedLimit, cursor);
        }

        return errors;
    }
}

// The body of POST /api/admin/{site}/quotes/{quoteNumber}/invoice. ExpectedStatus and ExpectedUpdatedAt are what the
// admin saw when they opened the quote (its version): the invoice is made only while the quote is still that.
public sealed record InvoiceConvertInput(string? ExpectedStatus, DateTimeOffset? ExpectedUpdatedAt);

public sealed record InvoiceConvert(QuoteStatus Expected, DateTimeOffset ExpectedUpdatedAt);

public static class InvoiceConvertValidator
{
    public static ValidationErrors Validate(InvoiceConvertInput? input, out InvoiceConvert? convert)
    {
        var errors = new ValidationErrors();
        convert = null;

        QuoteStatus expected = default;
        if (input?.ExpectedStatus is null || !QuoteWorkflow.TryParse(input.ExpectedStatus, out expected))
        {
            errors.Add("expectedStatus", "Send the status the quote had when you opened it.");
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the quote had when you opened it.");
        }

        if (errors.IsValid)
        {
            convert = new InvoiceConvert(expected, input!.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

// The body of PATCH /api/admin/{site}/invoices/{invoiceNumber}. Status is the move (absent for a save of the due date
// or the notes only), ExpectedStatus and ExpectedUpdatedAt are what the admin saw when they opened the invoice, DueOn
// is a Chicago date (absent keeps it), and Notes replaces the notes (absent leaves them, blank clears them).
public sealed record InvoicePatchInput(string? Status, string? ExpectedStatus, string? DueOn, string? Notes, DateTimeOffset? ExpectedUpdatedAt);

// A checked patch. To is null when the status does not move; DueOn is null when the due date is not sent; SetNotes
// says whether Notes replaces the stored ones (Notes is then null for "no notes").
public sealed record InvoicePatch(
    InvoiceStatus Expected,
    InvoiceStatus? To,
    DateOnly? DueOn,
    bool SetNotes,
    string? Notes,
    DateTimeOffset ExpectedUpdatedAt);

public static class InvoicePatchValidator
{
    public static ValidationErrors Validate(InvoicePatchInput? input, out InvoicePatch? patch)
    {
        var errors = new ValidationErrors();
        patch = null;

        InvoiceStatus expected = default;
        if (input?.ExpectedStatus is null || !InvoiceWorkflow.TryParse(input.ExpectedStatus, out expected))
        {
            errors.Add("expectedStatus", "Send the status the invoice had when you opened it.");
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the invoice had when you opened it.");
        }

        InvoiceStatus? to = null;
        if (input?.Status is { } status)
        {
            if (InvoiceWorkflow.TryParse(status, out var parsed))
            {
                to = parsed;
            }
            else
            {
                errors.Add("status", "Choose a status from the list.");
            }
        }

        DateOnly? dueOn = null;
        if (input?.DueOn is { } text)
        {
            if (AdminDates.TryDate(text, out var due))
            {
                dueOn = due;
            }
            else
            {
                errors.Add("dueOn", "Enter the due date as YYYY-MM-DD.");
            }
        }

        var notes = FieldRules.OptionalText(errors, "notes", input?.Notes, InvoiceRules.MaxNotesLength, "Notes");
        var setNotes = input?.Notes is not null;

        if (input is not null && input.Status is null && input.DueOn is null && !setNotes)
        {
            errors.Add("body", "Send a status, a due date, notes, or any of them.");
        }

        if (errors.IsValid)
        {
            patch = new InvoicePatch(expected, to, dueOn, setNotes, notes, input!.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

// The body of POST /api/admin/{site}/invoices/{invoiceNumber}/payments. Amount is dollars and cents, PaidOn a Chicago
// date, Method the name of a PaymentMethod. ExpectedUpdatedAt is the invoice's version when the admin opened it.
public sealed record PaymentInput(
    decimal? Amount,
    string? PaidOn,
    string? Method,
    string? Reference,
    string? Note,
    DateTimeOffset? ExpectedUpdatedAt);

// A checked payment. The amount is not yet compared with the balance: only the API reads that, under the invoice's lock.
public sealed record PaymentRequest(
    decimal Amount,
    DateOnly PaidOn,
    PaymentMethod Method,
    string? Reference,
    string? Note,
    DateTimeOffset ExpectedUpdatedAt);

public static class PaymentValidator
{
    // today is the Chicago date now: a payment cannot be dated after it.
    public static ValidationErrors Validate(PaymentInput? input, DateOnly today, out PaymentRequest? request)
    {
        var errors = new ValidationErrors();
        request = null;

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the invoice had when you opened it.");
        }

        decimal amount = default;
        if (input?.Amount is not { } sent)
        {
            errors.Add("amount", "Enter the amount.");
        }
        else if (sent <= 0m || sent > Money.Max || decimal.Round(sent, 2) != sent)
        {
            errors.Add("amount", "The amount must be over 0, in dollars and cents (at most 2 decimals).");
        }
        else
        {
            amount = sent;
        }

        DateOnly paidOn = default;
        if (!AdminDates.TryDate(input?.PaidOn, out paidOn))
        {
            errors.Add("paidOn", "Enter the date as YYYY-MM-DD, from 2000 on.");
        }
        else if (paidOn > today)
        {
            errors.Add("paidOn", "The payment date can't be after today.");
        }

        PaymentMethod method = default;
        if (!InvoiceRules.TryParseMethod(input?.Method, out method))
        {
            errors.Add("method", "Choose a payment method from the list.");
        }

        var reference = FieldRules.OptionalLine(errors, "reference", input?.Reference, InvoiceRules.MaxReferenceLength, "The reference");
        var note = FieldRules.OptionalText(errors, "note", input?.Note, InvoiceRules.MaxNoteLength, "The note");

        if (errors.IsValid)
        {
            request = new PaymentRequest(amount, paidOn, method, reference, note, input!.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

// The body of DELETE /api/admin/{site}/invoices/{invoiceNumber}/payments/{paymentId}.
public sealed record PaymentRemoveInput(DateTimeOffset? ExpectedUpdatedAt);

public static class PaymentRemoveValidator
{
    public static ValidationErrors Validate(PaymentRemoveInput? input, out DateTimeOffset expectedUpdatedAt)
    {
        var errors = new ValidationErrors();
        expectedUpdatedAt = default;
        if (input?.ExpectedUpdatedAt is not { } at)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the invoice had when you opened it.");
        }
        else
        {
            expectedUpdatedAt = at;
        }

        return errors;
    }
}
