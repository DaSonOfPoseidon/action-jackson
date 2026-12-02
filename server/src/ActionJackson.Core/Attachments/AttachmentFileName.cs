using System.Globalization;
using System.Text;

namespace ActionJackson.Core.Attachments;

// The name a file is stored under. It is display text only (the object key never contains it, and the audit log never
// holds it), but it reaches a page and a Content-Disposition header, so it is cleaned: no path, no control or
// direction-override character, NFC, at most MaxNameLength characters with the extension kept.
public static class AttachmentFileName
{
    public static string Clean(string? raw, string fallbackExtension)
    {
        var name = LastPart(raw ?? string.Empty);
        // NFC where the platform has the data. The server runs with InvariantGlobalization (no ICU in the image), where
        // Normalize leaves non-ASCII text as it is; the name is display text, so that costs only a different spelling.
        name = Normalize(name);

        var builder = new StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsHighSurrogate(c) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
            {
                builder.Append(c).Append(name[++i]);
            }
            else if (!char.IsSurrogate(c) && !IsRemoved(c))
            {
                // A lone surrogate is dropped: the database refuses text that is not valid UTF-8.
                builder.Append(c);
            }
        }

        var cleaned = builder.ToString().Trim();
        if (cleaned.All(c => c == '.' || char.IsWhiteSpace(c)))
        {
            return $"file.{fallbackExtension}";
        }

        return Cut(cleaned);
    }

    private static string Normalize(string name)
    {
        try
        {
            return name.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // A lone surrogate: the platform refuses to normalise it, and the name is kept as it came.
            return name;
        }
    }

    // Both separators: a Windows browser may send "C:\x\y.pdf" and a path may mix them.
    private static string LastPart(string name)
    {
        var cut = name.LastIndexOfAny(['/', '\\']);
        return cut < 0 ? name : name[(cut + 1)..];
    }

    private static bool IsRemoved(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        // The bidi marks and overrides: they can make "fdp.exe" read as "exe.pdf".
        || c is '\u061C' or '\u200E' or '\u200F' || c is >= '\u202A' and <= '\u202E' || c is >= '\u2066' and <= '\u2069';

    private static string Cut(string name)
    {
        if (name.Length <= AttachmentLimits.MaxNameLength)
        {
            return name;
        }

        var dot = name.LastIndexOf('.');
        var extension = dot > 0 ? name[dot..] : string.Empty;
        // An extension that is itself too long is only more text.
        if (extension.Length >= AttachmentLimits.MaxNameLength)
        {
            extension = string.Empty;
        }

        var stem = extension.Length > 0 ? name[..dot] : name;
        var room = AttachmentLimits.MaxNameLength - extension.Length;
        stem = stem[..room];
        // Never end the stem on half of a surrogate pair.
        if (stem.Length > 0 && char.IsHighSurrogate(stem[^1]))
        {
            stem = stem[..^1];
        }

        return stem + extension;
    }
}
