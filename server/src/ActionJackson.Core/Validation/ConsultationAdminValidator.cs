namespace ActionJackson.Core.Validation;

// Where a page of the admin's consultation list stops: the newest-first order is (created at, site, request
// number), so the cursor holds those three. See ListCursor for the text.
public sealed record ConsultationCursor(DateTimeOffset CreatedAt, Site Site, string RequestNumber)
{
    public string Encode() => ListCursor.Encode(CreatedAt, Site, RequestNumber);

    public static bool TryDecode(string? text, out ConsultationCursor? cursor)
    {
        cursor = null;
        if (!ListCursor.TryDecode(text, out var createdAt, out var site, out var number))
        {
            return false;
        }

        cursor = new ConsultationCursor(createdAt, site, number);
        return true;
    }
}

// The checked parameters of GET /api/admin/consultations.
public sealed record ConsultationListQuery(
    Site? Site,
    ConsultationStatus? Status,
    string? Search,
    int Limit,
    ConsultationCursor? Before);

public static class ConsultationListQueryValidator
{
    public const int DefaultLimit = ListParameters.DefaultLimit;
    public const int MaxLimit = ListParameters.MaxLimit;
    public const int MaxSearchLength = ListParameters.MaxSearchLength;

    // Every argument is the raw query-string text, or null when the parameter is absent. A parameter that is
    // blank counts as absent. The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(
        string? site,
        string? status,
        string? q,
        string? limit,
        string? before,
        out ConsultationListQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        var parsedSite = ListParameters.ParseSite(errors, site);

        ConsultationStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (ConsultationWorkflow.TryParse(status, out var found))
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

        ConsultationCursor? cursor = null;
        if (!string.IsNullOrWhiteSpace(before) && !ConsultationCursor.TryDecode(before, out cursor))
        {
            errors.Add("before", "The cursor is not valid.");
        }

        if (errors.IsValid)
        {
            query = new ConsultationListQuery(parsedSite, parsedStatus, search, parsedLimit, cursor);
        }

        return errors;
    }
}

// The body of PATCH /api/admin/{site}/consultations/{requestNumber}. Status is the move (absent for a notes-only
// save), ExpectedStatus is what the admin saw when they opened the request, and AdminNotes replaces the notes
// (absent or null leaves them, blank clears them). ExpectedUpdatedAt is the updated_at the admin saw, the request's
// version: the save lands only while it is still that, so a note typed over someone else's note at the same status
// is a conflict too, not a silent overwrite.
public sealed record ConsultationPatchInput(string? Status, string? ExpectedStatus, string? AdminNotes, DateTimeOffset? ExpectedUpdatedAt);

// A checked patch. To is null when the status does not move; SetNotes says whether Notes replaces the stored
// ones (Notes is then null for "no notes").
public sealed record ConsultationPatch(
    ConsultationStatus Expected,
    ConsultationStatus? To,
    bool SetNotes,
    string? Notes,
    DateTimeOffset ExpectedUpdatedAt);

public static class ConsultationPatchValidator
{
    public const int MaxNotesLength = 4000;

    public static ValidationErrors Validate(ConsultationPatchInput? input, out ConsultationPatch? patch)
    {
        var errors = new ValidationErrors();
        patch = null;

        ConsultationStatus expected = default;
        if (input?.ExpectedStatus is null || !ConsultationWorkflow.TryParse(input.ExpectedStatus, out expected))
        {
            errors.Add("expectedStatus", "Send the status the request had when you opened it.");
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the request had when you opened it.");
        }

        ConsultationStatus? to = null;
        if (input?.Status is { } status)
        {
            if (ConsultationWorkflow.TryParse(status, out var parsed))
            {
                to = parsed;
            }
            else
            {
                errors.Add("status", "Choose a status from the list.");
            }
        }

        var notes = FieldRules.OptionalText(errors, "adminNotes", input?.AdminNotes, MaxNotesLength, "Admin notes");
        var setNotes = input?.AdminNotes is not null;

        if (input is not null && input.Status is null && !setNotes)
        {
            errors.Add("body", "Send a status, admin notes, or both.");
        }

        if (errors.IsValid)
        {
            patch = new ConsultationPatch(expected, to, setNotes, notes, input!.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}
