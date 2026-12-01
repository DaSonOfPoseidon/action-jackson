using System.Text;

namespace ActionJackson.Api.Admin;

// Text helpers the admin's endpoints share.
internal static class AdminText
{
    // % _ and \ are the pattern characters of LIKE; the escape character is the backslash. A search is text, not a
    // pattern: after this, those characters match themselves.
    public static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    // An enum value as a sentence says it: "ConsultationScheduled" is "consultation scheduled", "NoShow" "no show".
    public static string Label<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        var text = new StringBuilder();
        foreach (var c in value.ToString())
        {
            if (char.IsUpper(c) && text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(text.Length == 0 ? c : char.ToLowerInvariant(c));
        }

        return text.ToString();
    }
}
