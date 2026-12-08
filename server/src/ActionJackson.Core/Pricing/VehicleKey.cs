using System.Globalization;
using System.Text;

namespace ActionJackson.Core.Pricing;

// The match key of a vehicle's make or model: the one copy, used for what is stored and for every lookup. "F-150", "f 150"
// and "F150" are one key, and so are "Mercedes-Benz" and "mercedes benz".
//
// Only letters and digits are kept, lower-cased with the invariant culture. Unicode normalization (NFKC) is not available:
// the server runs with InvariantGlobalization, where string.Normalize does nothing, so the folding is explicit and the same on
// every machine: a full-width letter or digit is its ASCII form, a combining mark is dropped (a decomposed "e" + diaeresis is
// "e"), and a precomposed Latin letter with an accent (Latin-1 and Latin Extended-A) is its base letter ("Citroën" and
// "Citroen" are one key). Anything else that is a letter or a digit is kept as it is. A text with no letter or digit has an
// empty key, which no entry may have.
public static class VehicleKey
{
    // The lower-case letters that carry an accent, grouped by the base letter they fold to.
    private static readonly (char Base, string Accented)[] Accents =
    [
        ('a', "àáâãäåāăą"),
        ('c', "çćĉċč"),
        ('d', "ď"),
        ('e', "èéêëēĕėęě"),
        ('g', "ĝğġģ"),
        ('h', "ĥ"),
        ('i', "ìíîïĩīĭį"),
        ('j', "ĵ"),
        ('k', "ķ"),
        ('l', "ĺļľ"),
        ('n', "ñńņň"),
        ('o', "òóôõöōŏő"),
        ('r', "ŕŗř"),
        ('s', "śŝşš"),
        ('t', "ţť"),
        ('u', "ùúûüũūŭůűų"),
        ('w', "ŵ"),
        ('y', "ýÿŷ"),
        ('z', "źżž"),
    ];

    private static readonly Dictionary<char, char> Folded = Accents
        .SelectMany(group => group.Accented.Select(accented => (accented, group.Base)))
        .ToDictionary(pair => pair.accented, pair => pair.Base);

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var key = new StringBuilder(text.Length);
        foreach (var lower in text.ToLowerInvariant())
        {
            // Full-width forms of ASCII (U+FF01 to U+FF5E) are the ASCII character.
            var c = lower is >= '！' and <= '～' ? (char)(lower - 0xFEE0) : lower;
            if (Folded.TryGetValue(c, out var plain))
            {
                c = plain;
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                key.Append(c);
            }
        }

        return key.ToString();
    }

    // True for a make or model that has a key.
    public static bool HasKey(string? text) => Normalize(text).Length > 0;
}
