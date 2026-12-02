using System.IO.Compression;
using System.Text;

namespace ActionJackson.Core.Attachments;

public enum AttachmentKind
{
    Pdf,
    Jpeg,
    Png,
    Gif,
    Docx,
    Doc,
    Text,
}

// What a file was found to be: its kind, the content type stored and served for it and the extension of that kind.
public sealed record AttachmentType(AttachmentKind Kind, string ContentType, string Extension);

// Decides the type of an uploaded file from its bytes. The client's Content-Type and the part's MIME header are never
// passed in and never read. The file name only narrows a type the bytes already decided (an OLE file is a .doc only if it
// is named so, since xls and msi share the signature; text has no signature at all, so it is text only if it is named
// .txt): it never widens one, and a name that disagrees with the bytes of a signed type is ignored.
public static class AttachmentTypes
{
    // The most entries a zip may declare before it is taken for a bomb.
    public const int MaxZipEntries = 10_000;

    // The size of the reads that scan a text file.
    public const int ReadBufferSize = 8192;

    public const string Refusal = "This type of file can't be attached. Use PDF, JPEG, PNG, GIF, text, DOC or DOCX.";

    private static readonly AttachmentType Pdf = new(AttachmentKind.Pdf, "application/pdf", "pdf");
    private static readonly AttachmentType Jpeg = new(AttachmentKind.Jpeg, "image/jpeg", "jpg");
    private static readonly AttachmentType Png = new(AttachmentKind.Png, "image/png", "png");
    private static readonly AttachmentType Gif = new(AttachmentKind.Gif, "image/gif", "gif");
    private static readonly AttachmentType Docx = new(
        AttachmentKind.Docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "docx");
    private static readonly AttachmentType Doc = new(AttachmentKind.Doc, "application/msword", "doc");
    private static readonly AttachmentType Text = new(AttachmentKind.Text, "text/plain; charset=utf-8", "txt");

    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Gif87 = "GIF87a"u8.ToArray();
    private static readonly byte[] Gif89 = "GIF89a"u8.ToArray();
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    // The type of the file in the stream (readable and seekable, read from its start), or null when it is none of the
    // allowed ones, including an empty file. Never throws for a hostile file.
    public static AttachmentType? Detect(Stream stream, string? fileName)
    {
        stream.Position = 0;
        if (stream.Length == 0)
        {
            return null;
        }

        Span<byte> head = stackalloc byte[8];
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        head = head[..read];

        if (head.StartsWith(PdfSignature))
        {
            return Pdf;
        }

        if (head.StartsWith(JpegSignature))
        {
            return Jpeg;
        }

        if (head.StartsWith(PngSignature))
        {
            return Png;
        }

        if (head.StartsWith(Gif87) || head.StartsWith(Gif89))
        {
            return Gif;
        }

        if (head.StartsWith(ZipSignature))
        {
            return IsWordDocument(stream) ? Docx : null;
        }

        if (head.StartsWith(OleSignature))
        {
            return HasExtension(fileName, ".doc") ? Doc : null;
        }

        return HasExtension(fileName, ".txt") && IsPlainText(stream) ? Text : null;
    }

    private static bool HasExtension(string? fileName, string extension) =>
        fileName is not null && fileName.Trim().EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    // A docx is a zip with [Content_Types].xml and word/document.xml. The end-of-directory record is read first, by hand,
    // so a zip that declares more than MaxZipEntries is refused before the library builds an object for each entry.
    private static bool IsWordDocument(Stream stream)
    {
        if (!TryReadDirectoryCount(stream, out var count) || count > MaxZipEntries)
        {
            return false;
        }

        try
        {
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return archive.Entries.Count <= MaxZipEntries
                && archive.GetEntry("[Content_Types].xml") is not null
                && archive.GetEntry("word/document.xml") is not null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    // The entry count of the end-of-central-directory record: the last 22 bytes of a zip, or earlier when it has a
    // comment (at most 65535 bytes). A count of 0xFFFF may be a zip64 file, which no word document of 50 MiB needs.
    private static bool TryReadDirectoryCount(Stream stream, out int count)
    {
        count = 0;
        const int recordLength = 22;
        var length = stream.Length;
        if (length < recordLength)
        {
            return false;
        }

        var window = (int)Math.Min(length, recordLength + ushort.MaxValue);
        var tail = new byte[window];
        stream.Position = length - window;
        stream.ReadExactly(tail);

        for (var at = window - recordLength; at >= 0; at--)
        {
            if (tail[at] != 0x50 || tail[at + 1] != 0x4B || tail[at + 2] != 0x05 || tail[at + 3] != 0x06)
            {
                continue;
            }

            var entries = tail[at + 10] | (tail[at + 11] << 8);
            if (entries == ushort.MaxValue)
            {
                return false;
            }

            count = entries;
            return true;
        }

        return false;
    }

    // Valid UTF-8 (a byte order mark is a valid character) with no control byte but tab, line feed, form feed and carriage
    // return. The decoder keeps its state between reads, so a letter split across two reads is still one letter.
    private static bool IsPlainText(Stream stream)
    {
        stream.Position = 0;
        var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetDecoder();
        var buffer = new byte[ReadBufferSize];
        var chars = new char[ReadBufferSize + 4];
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    var b = buffer[i];
                    if (b < 0x20 && b is not (0x09 or 0x0A or 0x0C or 0x0D))
                    {
                        return false;
                    }
                }

                decoder.GetChars(buffer, 0, read, chars, 0, flush: false);
            }

            // A file that ends inside a letter.
            decoder.GetChars([], 0, 0, chars, 0, flush: true);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
