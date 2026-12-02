using ActionJackson.Core.Attachments;

namespace ActionJackson.Core.Tests.Attachments;

public class AttachmentFileNameTests
{
    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\x\\y.pdf", "y.pdf")]
    [InlineData("a/b\\c/d.png", "d.png")]
    [InlineData("/etc/shadow", "shadow")]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("  spaced name.pdf  ", "spaced name.pdf")]
    [InlineData("two.dots.tar.gz", "two.dots.tar.gz")]
    public void A_path_is_stripped_to_its_last_part(string raw, string expected)
    {
        Assert.Equal(expected, AttachmentFileName.Clean(raw, "pdf"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/")]
    [InlineData("\u0001\u0002")]
    [InlineData("\u202E\u202D")]
    public void A_name_with_nothing_left_becomes_file_and_the_detected_extension(string? raw)
    {
        Assert.Equal("file.pdf", AttachmentFileName.Clean(raw, "pdf"));
    }

    [Fact]
    public void A_right_to_left_override_is_removed_so_an_extension_cannot_be_disguised()
    {
        Assert.Equal("invoicefdp.exe", AttachmentFileName.Clean("invoice\u202Efdp.exe", "pdf"));
    }

    [Theory]
    [InlineData("a\u202Ab\u202Bc\u202Cd\u202De\u202Ef", "abcdef")]
    [InlineData("a\u2066b\u2067c\u2068d\u2069e", "abcde")]
    [InlineData("a\u200Eb\u200Fc\u061Cd", "abcd")]
    [InlineData("a\u0000b\u001Fc\u007Fd\u0085e\u2028f\u2029g", "abcdefg")]
    [InlineData("tab\there\r\nnewline.txt", "tabherenewline.txt")]
    public void Control_and_bidi_characters_are_removed(string raw, string expected)
    {
        Assert.Equal(expected, AttachmentFileName.Clean(raw, "pdf"));
    }

    [Fact]
    public void A_lone_surrogate_is_removed_and_a_pair_is_kept()
    {
        Assert.Equal("ab\U0001F600c.pdf", AttachmentFileName.Clean("a\uD800b\U0001F600\uDC00c.pdf", "pdf"));
    }

    [Fact]
    public void A_long_name_is_cut_to_255_characters_and_keeps_its_extension()
    {
        var cleaned = AttachmentFileName.Clean(new string('a', 300) + ".pdf", "pdf");
        Assert.Equal(255, cleaned.Length);
        Assert.EndsWith(".pdf", cleaned);
        Assert.StartsWith(new string('a', 251), cleaned);
    }

    [Fact]
    public void A_name_of_exactly_255_characters_is_kept()
    {
        var raw = new string('a', 251) + ".pdf";
        Assert.Equal(raw, AttachmentFileName.Clean(raw, "pdf"));
    }

    [Fact]
    public void A_long_name_with_no_extension_is_cut_at_255()
    {
        Assert.Equal(new string('a', 255), AttachmentFileName.Clean(new string('a', 400), "pdf"));
    }

    [Fact]
    public void A_very_long_extension_is_cut_like_any_other_text()
    {
        var cleaned = AttachmentFileName.Clean("a." + new string('b', 400), "pdf");
        Assert.Equal(255, cleaned.Length);
    }

    [Fact]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        // 252 letters and an emoji (two UTF-16 units) that would be cut in half at 253 + the extension.
        var cleaned = AttachmentFileName.Clean(new string('a', 250) + "\U0001F600\U0001F600" + ".pdf", "pdf");
        Assert.True(cleaned.Length <= 255);
        Assert.EndsWith(".pdf", cleaned);
        for (var i = 0; i < cleaned.Length; i++)
        {
            if (char.IsHighSurrogate(cleaned[i]))
            {
                Assert.True(i + 1 < cleaned.Length && char.IsLowSurrogate(cleaned[i + 1]));
            }
            else
            {
                Assert.False(char.IsLowSurrogate(cleaned[i]) && (i == 0 || !char.IsHighSurrogate(cleaned[i - 1])));
            }
        }
    }

    [Fact]
    public void A_name_of_only_dots_and_spaces_is_empty()
    {
        Assert.Equal("file.png", AttachmentFileName.Clean(" . . ", "png"));
    }
}
