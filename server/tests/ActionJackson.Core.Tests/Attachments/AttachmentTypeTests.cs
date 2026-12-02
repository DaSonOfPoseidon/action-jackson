using System.IO.Compression;
using System.Text;
using ActionJackson.Core.Attachments;

namespace ActionJackson.Core.Tests.Attachments;

public class AttachmentTypeTests
{
    private static readonly byte[] PdfBytes = [.. "%PDF-1.7\n%"u8, 0xE2, 0xE3, .. "\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF\n"u8];
    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, .. "JFIF"u8, 0x00, 0xFF, 0xD9];
    private static readonly byte[] PngBytes = [0x89, .. "PNG"u8, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
    private static readonly byte[] OleBytes = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0, 0, 0, 0, 0];

    private static AttachmentType? Detect(byte[] bytes, string? name)
    {
        using var stream = new MemoryStream(bytes);
        return AttachmentTypes.Detect(stream, name);
    }

    private static byte[] Zip(params string[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write("<x/>");
            }
        }

        return memory.ToArray();
    }

    private static byte[] Docx() => Zip("[Content_Types].xml", "_rels/.rels", "word/document.xml");

    [Theory]
    [InlineData("a.pdf")]
    [InlineData("noextension")]
    [InlineData("")]
    [InlineData(null)]
    public void A_pdf_is_decided_by_its_bytes_not_its_name(string? name)
    {
        var type = Detect(PdfBytes, name);
        Assert.NotNull(type);
        Assert.Equal(AttachmentKind.Pdf, type.Kind);
        Assert.Equal("application/pdf", type.ContentType);
        Assert.Equal("pdf", type.Extension);
    }

    [Fact]
    public void A_jpeg_is_accepted()
    {
        var type = Detect(JpegBytes, "photo.jpg");
        Assert.Equal(AttachmentKind.Jpeg, type?.Kind);
        Assert.Equal("image/jpeg", type?.ContentType);
        Assert.Equal("jpg", type?.Extension);
    }

    [Fact]
    public void A_png_named_pdf_is_stored_as_a_png()
    {
        var type = Detect(PngBytes, "invoice.pdf");
        Assert.Equal(AttachmentKind.Png, type?.Kind);
        Assert.Equal("image/png", type?.ContentType);
        Assert.Equal("png", type?.Extension);
    }

    [Theory]
    [InlineData("GIF87a")]
    [InlineData("GIF89a")]
    public void A_gif_of_either_version_is_accepted(string signature)
    {
        var type = Detect([.. Encoding.ASCII.GetBytes(signature), 1, 0, 1, 0], "x.gif");
        Assert.Equal(AttachmentKind.Gif, type?.Kind);
        Assert.Equal("image/gif", type?.ContentType);
    }

    [Fact]
    public void A_gif_with_another_version_is_refused()
    {
        Assert.Null(Detect([.. "GIF90a"u8, 1, 0], "x.gif"));
    }

    [Fact]
    public void A_png_signature_cut_short_is_not_a_png()
    {
        Assert.Null(Detect(PngBytes[..7], "x.png"));
    }

    [Theory]
    [InlineData("MZ\u0090\u0000\u0003\u0000\u0000\u0000", "setup.pdf")]
    [InlineData("MZ\u0090\u0000\u0003\u0000\u0000\u0000", "setup.exe")]
    [InlineData("\u007FELF\u0002\u0001\u0001\u0000", "run.txt")]
    public void An_executable_is_refused_whatever_its_name(string content, string name)
    {
        Assert.Null(Detect(Encoding.Latin1.GetBytes(content), name));
    }

    [Fact]
    public void A_docx_is_a_zip_with_the_two_parts_of_a_word_document()
    {
        var type = Detect(Docx(), "letter.docx");
        Assert.Equal(AttachmentKind.Docx, type?.Kind);
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", type?.ContentType);
        Assert.Equal("docx", type?.Extension);
    }

    [Fact]
    public void A_docx_is_decided_by_its_bytes_not_its_name()
    {
        Assert.Equal(AttachmentKind.Docx, Detect(Docx(), "letter.pdf")?.Kind);
    }

    [Theory]
    [InlineData("[Content_Types].xml")]
    [InlineData("word/document.xml")]
    public void A_zip_missing_one_part_of_a_word_document_is_refused(string only)
    {
        Assert.Null(Detect(Zip(only, "other.xml"), "x.docx"));
    }

    [Fact]
    public void A_zip_that_is_not_a_word_document_is_refused()
    {
        Assert.Null(Detect(Zip("a.txt", "b.txt"), "x.zip"));
        Assert.Null(Detect(Zip("xl/workbook.xml", "[Content_Types].xml"), "x.xlsx"));
    }

    [Fact]
    public void A_zip_with_too_many_entries_is_refused_even_if_it_has_the_word_parts()
    {
        var names = new List<string> { "[Content_Types].xml", "word/document.xml" };
        names.AddRange(Enumerable.Range(0, AttachmentTypes.MaxZipEntries).Select(i => $"f{i}.txt"));
        Assert.True(names.Count > AttachmentTypes.MaxZipEntries);
        Assert.Null(Detect(Zip([.. names]), "bomb.docx"));
    }

    [Fact]
    public void A_zip_of_exactly_the_most_entries_is_accepted()
    {
        var names = new List<string> { "[Content_Types].xml", "word/document.xml" };
        names.AddRange(Enumerable.Range(0, AttachmentTypes.MaxZipEntries - 2).Select(i => $"f{i}.txt"));
        Assert.Equal(AttachmentTypes.MaxZipEntries, names.Count);
        Assert.Equal(AttachmentKind.Docx, Detect(Zip([.. names]), "big.docx")?.Kind);
    }

    [Fact]
    public void A_truncated_zip_is_refused_without_an_exception()
    {
        var zip = Docx();
        Assert.Null(Detect(zip[..(zip.Length / 2)], "cut.docx"));
        Assert.Null(Detect([0x50, 0x4B, 0x03, 0x04], "cut.docx"));
    }

    [Fact]
    public void A_zip_whose_directory_offset_is_poisoned_is_refused_without_an_exception()
    {
        var zip = Docx();
        // The end-of-directory record is the last 22 bytes: poison its offset of the directory (bytes 16 to 19).
        for (var i = zip.Length - 6; i < zip.Length - 2; i++)
        {
            zip[i] = 0xFF;
        }

        Assert.Null(Detect(zip, "lie.docx"));
    }

    [Theory]
    [InlineData("old.doc", AttachmentKind.Doc)]
    [InlineData("OLD.DOC", AttachmentKind.Doc)]
    [InlineData("sheet.xls", null)]
    [InlineData("setup.msi", null)]
    [InlineData("old.docx", null)]
    [InlineData("old", null)]
    [InlineData(null, null)]
    public void An_ole_file_is_a_doc_only_with_a_doc_name(string? name, AttachmentKind? expected)
    {
        var type = Detect(OleBytes, name);
        Assert.Equal(expected, type?.Kind);
        if (expected is not null)
        {
            Assert.Equal("application/msword", type!.ContentType);
            Assert.Equal("doc", type.Extension);
        }
    }

    [Fact]
    public void Plain_text_needs_a_txt_name()
    {
        var bytes = "Hello,\r\n\ttab and form feed\f done.\n"u8.ToArray();
        var type = Detect(bytes, "notes.txt");
        Assert.Equal(AttachmentKind.Text, type?.Kind);
        Assert.Equal("text/plain; charset=utf-8", type?.ContentType);
        Assert.Equal("txt", type?.Extension);
        Assert.Equal(AttachmentKind.Text, Detect(bytes, "NOTES.TXT")?.Kind);
        Assert.Null(Detect(bytes, "notes.pdf"));
        Assert.Null(Detect(bytes, "notes"));
        Assert.Null(Detect(bytes, null));
    }

    [Fact]
    public void Text_with_a_byte_order_mark_and_non_ascii_letters_is_accepted()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("Café 日本語 \U0001F600")).ToArray();
        Assert.Equal(AttachmentKind.Text, Detect(bytes, "a.txt")?.Kind);
    }

    [Fact]
    public void Text_with_a_multibyte_letter_split_across_the_read_buffer_is_accepted()
    {
        // The last byte of the first buffer is the first byte of a two-byte letter.
        var bytes = Enumerable.Repeat((byte)'a', AttachmentTypes.ReadBufferSize - 1).Concat("étail"u8.ToArray()).ToArray();
        Assert.Equal(AttachmentKind.Text, Detect(bytes, "a.txt")?.Kind);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x01)]
    [InlineData(0x08)]
    [InlineData(0x0B)]
    [InlineData(0x0E)]
    [InlineData(0x1B)]
    [InlineData(0x1F)]
    public void Text_with_a_control_byte_is_refused(int control)
    {
        var bytes = "before X after"u8.ToArray();
        bytes[7] = (byte)control;
        Assert.Null(Detect(bytes, "a.txt"));
    }

    [Fact]
    public void Text_with_a_control_byte_past_the_first_buffer_is_refused()
    {
        var bytes = Enumerable.Repeat((byte)'a', AttachmentTypes.ReadBufferSize * 2 + 5).ToArray();
        bytes[^3] = 0;
        Assert.Null(Detect(bytes, "a.txt"));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x41 })]
    [InlineData(new byte[] { 0xC3, 0x28 })]
    [InlineData(new byte[] { 0x41, 0xE2, 0x82 })]
    [InlineData(new byte[] { 0xED, 0xA0, 0x80 })]
    public void Text_that_is_not_valid_utf8_is_refused(byte[] bytes)
    {
        Assert.Null(Detect(bytes, "a.txt"));
    }

    [Fact]
    public void A_file_with_no_bytes_is_refused()
    {
        Assert.Null(Detect([], "a.txt"));
        Assert.Null(Detect([], "a.pdf"));
    }

    [Fact]
    public void The_stream_is_read_from_its_start_whatever_its_position()
    {
        using var stream = new MemoryStream(PdfBytes) { Position = 5 };
        Assert.Equal(AttachmentKind.Pdf, AttachmentTypes.Detect(stream, "a.pdf")?.Kind);
    }

    [Fact]
    public void The_size_limit_is_50_MiB_exactly()
    {
        Assert.Equal(52_428_800L, AttachmentLimits.MaxBytes);
        Assert.True(AttachmentLimits.IsWithin(AttachmentLimits.MaxBytes));
        Assert.False(AttachmentLimits.IsWithin(AttachmentLimits.MaxBytes + 1));
        Assert.True(AttachmentLimits.IsWithin(1));
        Assert.False(AttachmentLimits.IsWithin(-1));
    }

    [Fact]
    public void The_body_limit_leaves_room_for_the_multipart_framing()
    {
        Assert.Equal(AttachmentLimits.MaxBytes + 64 * 1024, AttachmentLimits.MaxRequestBytes);
    }
}
