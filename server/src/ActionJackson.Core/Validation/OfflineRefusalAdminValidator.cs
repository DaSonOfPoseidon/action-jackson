using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ActionJackson.Core.Validation;

// The two kinds of public write the edge queues while the API is down and replays afterwards; a refused replay is kept with its kind
// (the offline_refusals table checks the same two words).
public static class OfflineRefusalKinds
{
    public const string Consultation = "consultation";
    public const string Booking = "booking";

    public static readonly IReadOnlyList<string> All = [Consultation, Booking];
}

// Where a page of the admin's refusal list stops: the order is newest received first, then the site's name, then the id high to low, so
// the cursor holds those three. The text is base64url of "<ticks>.<site>.<id as 32 hex digits>", read back strictly: it is untrusted
// input, and anything that is not exactly what Encode writes is refused. (ListCursor is the business lists' copy: it holds an eight
// digit number, which a refusal does not have.)
public sealed partial record OfflineRefusalCursor(DateTimeOffset ReceivedAt, Site Site, Guid Id)
{
    private const int MaxLength = 120;

    public string Encode()
    {
        var payload = $"{ReceivedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}.{Site.Schema()}.{Id.ToString("N", CultureInfo.InvariantCulture)}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? text, out OfflineRefusalCursor? cursor)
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
            || !BusinessSites.TryParse(match.Groups[2].Value, out var site)
            || !Guid.TryParseExact(match.Groups[3].Value, "N", out var id))
        {
            return false;
        }

        var decoded = new OfflineRefusalCursor(new DateTimeOffset(ticks, TimeSpan.Zero), site, id);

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

    [GeneratedRegex("^([0-9]{1,19})\\.([a-z]+)\\.([0-9a-f]{32})$", RegexOptions.CultureInvariant)]
    private static partial Regex Payload();
}

// The checked parameters of GET /api/admin/offline-refusals.
public sealed record OfflineRefusalListQuery(Site? Site, int Limit, OfflineRefusalCursor? Before);

public static class OfflineRefusalListQueryValidator
{
    // Every argument is the raw query-string text, or null when the parameter is absent. A parameter that is blank counts as absent.
    // The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(string? site, string? limit, string? before, out OfflineRefusalListQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        var parsedSite = ListParameters.ParseSite(errors, site);
        var parsedLimit = ListParameters.ParseLimit(errors, limit);
        OfflineRefusalCursor? cursor = null;
        if (!string.IsNullOrWhiteSpace(before) && !OfflineRefusalCursor.TryDecode(before, out cursor))
        {
            errors.Add("before", "The cursor is not valid.");
        }

        if (errors.IsValid)
        {
            query = new OfflineRefusalListQuery(parsedSite, parsedLimit, cursor);
        }

        return errors;
    }
}
