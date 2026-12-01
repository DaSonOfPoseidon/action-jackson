using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ActionJackson.Core.Validation;

// Which numbers a list's cursor holds: 8 digits (a consultation request or a quote) or an invoice number. A list
// reads only its own kind: an invoice cursor given to the quote list is refused, as the other way round.
internal enum CursorNumber
{
    EightDigits,
    Invoice,
}

// The text of a cursor of an admin list ordered newest first by (created at, site, number): the three values,
// base64url. A site is told apart by its schema name, and the numbers are only unique within a site. The text is
// opaque to the client and read back strictly, since it is untrusted input: anything that is not exactly what
// Encode writes is refused. The consultation, quote and invoice lists share it, so their cursors cannot drift apart.
internal static partial class ListCursor
{
    private const int MaxLength = 120;

    public static string Encode(DateTimeOffset createdAt, Site site, string number)
    {
        var payload = $"{createdAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}.{site.Schema()}.{number}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(
        string? text,
        out DateTimeOffset createdAt,
        out Site site,
        out string number,
        CursorNumber kind = CursorNumber.EightDigits)
    {
        createdAt = default;
        site = default;
        number = "";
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
            || !BusinessSites.TryParse(match.Groups[2].Value, out var parsedSite))
        {
            return false;
        }

        var decodedAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        var decodedNumber = match.Groups[3].Value;
        if (kind == CursorNumber.Invoice ? !InvoiceRules.IsNumber(decodedNumber) : !EightDigits().IsMatch(decodedNumber))
        {
            return false;
        }

        // Only the one spelling Encode writes: no leading zeros, no other way to say the same cursor.
        if (Encode(decodedAt, parsedSite, decodedNumber) != text)
        {
            return false;
        }

        createdAt = decodedAt;
        site = parsedSite;
        number = decodedNumber;
        return true;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Base64Url();

    [GeneratedRegex("^([0-9]{1,19})\\.([a-z]+)\\.([0-9A-Z-]{8,16})$", RegexOptions.CultureInvariant)]
    private static partial Regex Payload();

    [GeneratedRegex("^[0-9]{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex EightDigits();
}

// The query-string parameters the admin lists have in common (site, q, limit). Each adds its fixed sentence to
// the errors under the parameter's name. A parameter that is blank counts as absent.
internal static partial class ListParameters
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    public const int MaxSearchLength = 100;

    public static Site? ParseSite(ValidationErrors errors, string? site)
    {
        if (string.IsNullOrWhiteSpace(site))
        {
            return null;
        }

        if (BusinessSites.TryParse(site, out var found))
        {
            return found;
        }

        errors.Add("site", "Choose lan or car.");
        return null;
    }

    public static string? ParseSearch(ValidationErrors errors, string? q)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return null;
        }

        var search = q.Trim();
        if (search.Length > MaxSearchLength)
        {
            errors.Add("q", $"The search must be at most {MaxSearchLength} characters.");
        }
        else if (!FieldRules.IsSingleLine(search))
        {
            errors.Add("q", "The search has characters that are not allowed.");
        }

        return search;
    }

    public static int ParseLimit(ValidationErrors errors, string? limit)
    {
        var parsed = DefaultLimit;
        if (!string.IsNullOrWhiteSpace(limit)
            && (!DigitsOnly().IsMatch(limit)
                || !int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out parsed)
                || parsed is < 1 or > MaxLimit))
        {
            errors.Add("limit", $"The limit must be a whole number from 1 to {MaxLimit}.");
            return DefaultLimit;
        }

        return parsed;
    }

    [GeneratedRegex("^[0-9]{1,9}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsOnly();
}
