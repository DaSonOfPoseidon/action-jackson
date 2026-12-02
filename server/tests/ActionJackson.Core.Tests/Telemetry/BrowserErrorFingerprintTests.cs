using ActionJackson.Core.Telemetry;

namespace ActionJackson.Core.Tests.Telemetry;

public class BrowserErrorFingerprintTests
{
    private const string Chrome =
        "TypeError: x is not a function\n    at renderCard (https://lan.actionjacksoninstalls.com/main-5ZQYB3WK.js:10:23)\n    at https://lan.actionjacksoninstalls.com/main-5ZQYB3WK.js:99:1";

    [Fact]
    public void It_is_sixty_four_lower_case_hex_characters()
    {
        var fingerprint = BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome);
        Assert.Matches("^[0-9a-f]{64}$", fingerprint);
    }

    [Fact]
    public void The_same_input_gives_the_same_fingerprint() =>
        Assert.Equal(
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome),
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome));

    [Fact]
    public void Two_messages_that_differ_only_in_numbers_give_one_fingerprint() =>
        Assert.Equal(
            BrowserErrorFingerprint.Of(Site.Lan, "RangeError", "Invalid index 41 of 100", Chrome),
            BrowserErrorFingerprint.Of(Site.Lan, "RangeError", "Invalid index 7 of 3", Chrome));

    [Fact]
    public void Hex_runs_and_uuids_in_a_message_are_masked()
    {
        var one = BrowserErrorFingerprint.Of(Site.Lan, "Error", "request 3f2a9c1de8 failed for 123e4567-e89b-12d3-a456-426614174000", null);
        var two = BrowserErrorFingerprint.Of(Site.Lan, "Error", "request 00ffeeddcc failed for 99999999-0000-4000-8000-000000000000", null);
        Assert.Equal(one, two);
    }

    [Fact]
    public void A_different_message_gives_a_different_fingerprint() =>
        Assert.NotEqual(
            BrowserErrorFingerprint.Of(Site.Lan, "Error", "network down", null),
            BrowserErrorFingerprint.Of(Site.Lan, "Error", "cache miss", null));

    [Fact]
    public void A_newline_moved_between_the_name_and_the_message_gives_a_different_fingerprint() =>
        Assert.NotEqual(
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError\nx", "y", null),
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "x\ny", null));

    [Fact]
    public void A_different_site_or_name_gives_a_different_fingerprint()
    {
        var baseline = BrowserErrorFingerprint.Of(Site.Lan, "Error", "boom", Chrome);
        Assert.NotEqual(baseline, BrowserErrorFingerprint.Of(Site.Car, "Error", "boom", Chrome));
        Assert.NotEqual(baseline, BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome));
    }

    [Fact]
    public void Line_and_column_numbers_are_ignored()
    {
        var moved = Chrome.Replace(":10:23", ":812:4", StringComparison.Ordinal);
        Assert.Equal(
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome),
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", moved));
    }

    [Fact]
    public void A_query_string_on_the_script_is_ignored()
    {
        var withQuery = Chrome.Replace("main-5ZQYB3WK.js:10", "main-5ZQYB3WK.js?v=2&t=99:10", StringComparison.Ordinal);
        Assert.Equal(
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome),
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", withQuery));
    }

    [Fact]
    public void Only_the_first_frame_counts()
    {
        var lines = Chrome.Split('\n');
        var other = lines[0] + "\n" + lines[1] + "\n    at somethingElse (https://x/y.js:1:1)";
        Assert.Equal(
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome),
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", other));
    }

    [Fact]
    public void A_different_first_function_gives_a_different_fingerprint()
    {
        var other = Chrome.Replace("renderCard", "renderRow", StringComparison.Ordinal);
        Assert.NotEqual(
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", Chrome),
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", other));
    }

    [Fact]
    public void A_firefox_frame_is_read_like_a_chrome_frame()
    {
        var firefox = "renderCard@https://lan.actionjacksoninstalls.com/main-5ZQYB3WK.js:10:23\nother@https://x/y.js:2:2";
        var moved = "renderCard@https://lan.actionjacksoninstalls.com/main-5ZQYB3WK.js:11:99";
        Assert.Equal(
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", firefox),
            BrowserErrorFingerprint.Of(Site.Lan, "TypeError", "boom", moved));
    }

    [Fact]
    public void A_stack_with_no_frame_is_the_same_as_no_stack() =>
        Assert.Equal(
            BrowserErrorFingerprint.Of(Site.Lan, "Error", "boom", null),
            BrowserErrorFingerprint.Of(Site.Lan, "Error", "boom", "Error: boom"));

    [Fact]
    public void The_fields_do_not_run_together() =>
        // name "ab" + message "c" must not equal name "a" + message "bc".
        Assert.NotEqual(
            BrowserErrorFingerprint.Of(Site.Lan, "ab", "c", null),
            BrowserErrorFingerprint.Of(Site.Lan, "a", "bc", null));
}
