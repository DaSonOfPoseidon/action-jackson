using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ActionJackson.Core.Telemetry;

// Groups the errors a browser reports. The same fault gives the same fingerprint across visitors, requests and
// redeploys. What goes in: the site, the error's name, the message with its numbers masked, and the first stack
// frame's function and file (no line, column or query). The masking keeps the number of rows bounded: a message such
// as "Invalid index 41" would otherwise make a group for every index.
public static partial class BrowserErrorFingerprint
{
    private const string Mask = "#";

    public static string Of(Site site, string name, string message, string? stack)
    {
        var (function, file) = FirstFrame(stack);

        // A name and a message may hold a newline or a tab (the beacon keeps both), so no separator character is safe.
        // Each field is written as its length, a colon and its text: "ab" + "c" and "a" + "bc" are never the same input,
        // whatever the fields contain.
        var text = string.Concat(
            Field(site.Schema()),
            Field(name),
            Field(MaskVolatile(message)),
            Field(function),
            Field(MaskVolatile(file)));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string Field(string value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value.Length}:{value}");

    // UUIDs, then hex runs of 8 or more characters, then every remaining digit run, each as one mark.
    internal static string MaskVolatile(string text) =>
        Digits().Replace(HexRuns().Replace(Uuids().Replace(text, Mask), Mask), Mask);

    // The function and the script's path of the first frame, or two empty strings when the stack has none. Chrome
    // writes "    at fn (https://host/file.js:10:5)" or "    at https://host/file.js:10:5"; Firefox and Safari write
    // "fn@https://host/file.js:10:5". Lines that are neither (Chrome's "TypeError: message" header) are skipped.
    internal static (string Function, string File) FirstFrame(string? stack)
    {
        if (string.IsNullOrEmpty(stack))
        {
            return (string.Empty, string.Empty);
        }

        foreach (var raw in stack.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("at ", StringComparison.Ordinal))
            {
                var rest = line[3..].Trim();
                var open = rest.EndsWith(')') ? rest.LastIndexOf(" (", StringComparison.Ordinal) : -1;
                return open >= 0
                    ? (rest[..open].Trim(), FilePath(rest[(open + 2)..^1]))
                    : (string.Empty, FilePath(rest));
            }

            var at = line.IndexOf('@', StringComparison.Ordinal);
            if (at >= 0 && line.Contains("://", StringComparison.Ordinal) && line.IndexOf("://", StringComparison.Ordinal) > at)
            {
                return (line[..at].Trim(), FilePath(line[(at + 1)..]));
            }
        }

        return (string.Empty, string.Empty);
    }

    // The location without ":line:column", and without a query or fragment (a cache-busting "?v=2").
    private static string FilePath(string location)
    {
        var text = LineColumn().Replace(location.Trim(), string.Empty);
        var cut = text.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            text = text[..cut];
        }

        return text;
    }

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex Uuids();

    [GeneratedRegex(@"[0-9a-fA-F]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex HexRuns();

    [GeneratedRegex(@"[0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();

    [GeneratedRegex(@"(:[0-9]+){1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex LineColumn();
}
