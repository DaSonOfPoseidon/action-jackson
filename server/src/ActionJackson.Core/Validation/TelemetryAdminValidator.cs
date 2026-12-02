using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ActionJackson.Core.Validation;

// The checked parameters of GET /api/admin/telemetry/visits: the Chicago dates From to To, both included, and one
// public site or all four.
public sealed record VisitsQuery(Site? Site, DateOnly From, DateOnly To);

public static class VisitsQueryValidator
{
    // The most days after the first date the last one may be: the retention (Telemetry:RetentionDays, 183 by default),
    // since a row older than that has been deleted and a longer window could only ask for nothing.
    public const int MaxRangeDays = 183;

    // Every argument is the raw query-string text, or null when the parameter is absent. A blank site counts as
    // absent; the two dates are required. Every date is compared with its allowed range here, before the handler
    // builds a window of instants from it. The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(string? site, string? from, string? to, out VisitsQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        var parsedSite = TelemetryParameters.ParseSite(errors, site);

        var fromOk = AdminDates.TryDate(from, out var start);
        if (!fromOk)
        {
            errors.Add("from", "Enter the first date as YYYY-MM-DD.");
        }

        var toOk = AdminDates.TryDate(to, out var end);
        if (!toOk)
        {
            errors.Add("to", "Enter the last date as YYYY-MM-DD.");
        }

        if (fromOk && toOk)
        {
            if (end < start)
            {
                errors.Add("to", "The last date must not be before the first.");
            }
            else if (end.DayNumber - start.DayNumber > MaxRangeDays)
            {
                errors.Add("to", $"Ask for at most {MaxRangeDays} days after the first date.");
            }
        }

        if (errors.IsValid)
        {
            query = new VisitsQuery(parsedSite, start, end);
        }

        return errors;
    }
}

// Where a page of the admin's error list stops. The order is newest first by (last seen, source, id), the source
// by its name in ordinal order, so the cursor holds those three; the two tables number their rows apart, so the id
// alone is not enough. The text is opaque to the client and read back strictly, since it is untrusted input:
// anything that is not exactly what Encode writes is refused. (ListCursor is the business lists' copy, bound to a
// business site and a request, quote or invoice number; this list has neither.)
public sealed partial record ErrorCursor(DateTimeOffset LastSeen, ErrorSource Source, long Id)
{
    private const int MaxLength = 120;

    public string Encode()
    {
        var payload = string.Create(CultureInfo.InvariantCulture, $"{LastSeen.UtcTicks}.{Source}.{Id}");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? text, out ErrorCursor? cursor)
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
            || !TelemetryParameters.TryParseSource(match.Groups[2].Value, out var source)
            || !long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || id < 1)
        {
            return false;
        }

        var decoded = new ErrorCursor(new DateTimeOffset(ticks, TimeSpan.Zero), source, id);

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

    [GeneratedRegex("^([0-9]{1,19})\\.([A-Za-z]+)\\.([0-9]{1,18})$", RegexOptions.CultureInvariant)]
    private static partial Regex Payload();
}

// The checked parameters of GET /api/admin/telemetry/errors. Source and Site are null for "any"; Before is the
// cursor of the last row of the previous page.
public sealed record ErrorListQuery(ErrorSource? Source, Site? Site, string? Search, int Limit, ErrorCursor? Before);

public static class ErrorListQueryValidator
{
    // Every argument is the raw query-string text, or null when the parameter is absent. A parameter that is blank
    // counts as absent. The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(
        string? source,
        string? site,
        string? q,
        string? limit,
        string? before,
        out ErrorListQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        ErrorSource? parsedSource = null;
        if (!string.IsNullOrWhiteSpace(source))
        {
            if (TelemetryParameters.TryParseSource(source, out var found))
            {
                parsedSource = found;
            }
            else
            {
                errors.Add("source", "Choose Api or Browser.");
            }
        }

        var parsedSite = TelemetryParameters.ParseSite(errors, site);
        var search = ListParameters.ParseSearch(errors, q);
        var parsedLimit = ListParameters.ParseLimit(errors, limit);

        ErrorCursor? cursor = null;
        if (!string.IsNullOrWhiteSpace(before) && !ErrorCursor.TryDecode(before, out cursor))
        {
            errors.Add("before", "The cursor is not valid.");
        }

        if (errors.IsValid)
        {
            query = new ErrorListQuery(parsedSource, parsedSite, search, parsedLimit, cursor);
        }

        return errors;
    }
}

internal static class TelemetryParameters
{
    // A public site (main, lan, car or dev), exactly: no other case, no padding, and not "admin". A blank counts as absent.
    public static Site? ParseSite(ValidationErrors errors, string? site)
    {
        if (string.IsNullOrWhiteSpace(site))
        {
            return null;
        }

        if (PublicSites.TryParse(site, out var found))
        {
            return found;
        }

        errors.Add("site", "Choose main, lan, car or dev.");
        return null;
    }

    // The two sources the admin lists, by the enum's name exactly. Edge is in the enum for a later intake and has no table.
    public static bool TryParseSource(string? text, out ErrorSource source)
    {
        source = default;
        if (string.Equals(text, nameof(ErrorSource.Api), StringComparison.Ordinal))
        {
            source = ErrorSource.Api;
            return true;
        }

        if (string.Equals(text, nameof(ErrorSource.Browser), StringComparison.Ordinal))
        {
            source = ErrorSource.Browser;
            return true;
        }

        return false;
    }
}
