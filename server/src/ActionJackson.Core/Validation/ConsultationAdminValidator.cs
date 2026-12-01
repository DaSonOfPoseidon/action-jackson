using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ActionJackson.Core.Validation;

// Where a page of the admin's consultation list stops: the newest-first order is (created at, site, request
// number), so the cursor holds those three. A site is told apart by its schema name, and the numbers are only
// unique within a site. The text is opaque to the client (base64url) and read back strictly, since it is
// untrusted input: anything that is not exactly what Encode writes is refused.
public sealed partial record ConsultationCursor(DateTimeOffset CreatedAt, Site Site, string RequestNumber)
{
    private const int MaxLength = 120;

    public string Encode()
    {
        var payload = $"{CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}.{Site.Schema()}.{RequestNumber}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? text, out ConsultationCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || !Base64Url().IsMatch(text))
        {
            return false;
        }

        string payload;
        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
            payload = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(padded));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return false;
        }

        var match = Payload().Match(payload);
        if (!match.Success
            || !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTime.MaxValue.Ticks
            || !BusinessSites.TryParse(match.Groups[2].Value, out var site))
        {
            return false;
        }

        var decoded = new ConsultationCursor(new DateTimeOffset(ticks, TimeSpan.Zero), site, match.Groups[3].Value);

        // Only the one spelling Encode writes: no leading zeros, no other way to say the same cursor.
        if (decoded.Encode() != text)
        {
            return false;
        }

        cursor = decoded;
        return true;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Base64Url();

    [GeneratedRegex("^([0-9]{1,19})\\.([a-z]+)\\.([0-9]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex Payload();
}

// The checked parameters of GET /api/admin/consultations.
public sealed record ConsultationListQuery(
    Site? Site,
    ConsultationStatus? Status,
    string? Search,
    int Limit,
    ConsultationCursor? Before);

public static partial class ConsultationListQueryValidator
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    public const int MaxSearchLength = 100;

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

        Site? parsedSite = null;
        if (!string.IsNullOrWhiteSpace(site))
        {
            if (BusinessSites.TryParse(site, out var found))
            {
                parsedSite = found;
            }
            else
            {
                errors.Add("site", "Choose lan or car.");
            }
        }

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

        string? search = null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            search = q.Trim();
            if (search.Length > MaxSearchLength)
            {
                errors.Add("q", $"The search must be at most {MaxSearchLength} characters.");
            }
            else if (!FieldRules.IsSingleLine(search))
            {
                errors.Add("q", "The search has characters that are not allowed.");
            }
        }

        var parsedLimit = DefaultLimit;
        if (!string.IsNullOrWhiteSpace(limit))
        {
            if (!DigitsOnly().IsMatch(limit)
                || !int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out parsedLimit)
                || parsedLimit is < 1 or > MaxLimit)
            {
                errors.Add("limit", $"The limit must be a whole number from 1 to {MaxLimit}.");
            }
        }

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

    [GeneratedRegex("^[0-9]{1,9}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsOnly();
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
