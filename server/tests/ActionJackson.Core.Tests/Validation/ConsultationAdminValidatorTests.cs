using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class ConsultationAdminValidatorTests
{
    private static readonly DateTimeOffset Moment = new(2026, 11, 20, 15, 30, 12, TimeSpan.Zero);

    // ---- the list query ----

    private static ValidationErrors List(
        out ConsultationListQuery? query,
        string? site = null,
        string? status = null,
        string? q = null,
        string? limit = null,
        string? before = null) =>
        ConsultationListQueryValidator.Validate(site, status, q, limit, before, out query);

    [Fact]
    public void An_empty_query_lists_everything_with_the_default_limit()
    {
        var errors = List(out var query);

        Assert.True(errors.IsValid);
        Assert.Equal(new ConsultationListQuery(null, null, null, 50, null), query);
    }

    [Fact]
    public void Blank_parameters_count_as_absent()
    {
        var errors = List(out var query, site: "", status: " ", q: "  ", limit: "", before: "");

        Assert.True(errors.IsValid);
        Assert.Equal(new ConsultationListQuery(null, null, null, 50, null), query);
    }

    [Fact]
    public void Every_parameter_is_read()
    {
        var cursor = new ConsultationCursor(Moment, Site.Car, "12345678");

        var errors = List(out var query, "car", "Contacted", "  jane ", "7", cursor.Encode());

        Assert.True(errors.IsValid);
        Assert.Equal(new ConsultationListQuery(Site.Car, ConsultationStatus.Contacted, "jane", 7, cursor), query);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("dev")]
    [InlineData("LAN")]
    [InlineData("lan,car")]
    [InlineData("0")]
    [InlineData("../lan")]
    public void An_unknown_site_is_refused(string site)
    {
        var errors = List(out var query, site: site);

        Assert.Equal(["site"], errors.Keys);
        Assert.Null(query);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("NEW")]
    [InlineData("0")]
    [InlineData("Pending")]
    [InlineData("New,Closed")]
    [InlineData("-1")]
    public void An_unknown_or_miscased_status_is_refused(string status)
    {
        Assert.Equal(["status"], List(out _, status: status).Keys);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-5")]
    [InlineData("many")]
    [InlineData("1.5")]
    [InlineData("99999999999999999999")]
    [InlineData("+5")]
    public void A_limit_outside_1_to_100_is_refused(string limit)
    {
        Assert.Equal(["limit"], List(out _, limit: limit).Keys);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("100")]
    public void The_edges_of_the_limit_are_allowed(string limit)
    {
        Assert.True(List(out var query, limit: limit).IsValid);
        Assert.Equal(int.Parse(limit), query!.Limit);
    }

    [Fact]
    public void A_search_of_100_characters_is_allowed_and_101_is_not()
    {
        Assert.True(List(out _, q: new string('a', 100)).IsValid);
        Assert.Equal(["q"], List(out _, q: new string('a', 101)).Keys);
    }

    [Theory]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public void A_search_with_control_characters_is_refused(string q)
    {
        Assert.Equal(["q"], List(out _, q: q).Keys);
    }

    [Fact]
    public void A_search_with_half_a_surrogate_pair_is_refused()
    {
        // Built at run time: an attribute argument cannot carry a lone surrogate.
        Assert.Equal(["q"], List(out _, q: "a" + new string('\ud800', 1)).Keys);
    }

    [Fact]
    public void Wildcards_in_a_search_are_just_text_here()
    {
        Assert.True(List(out var query, q: "100%_\\").IsValid);
        Assert.Equal("100%_\\", query!.Search);
    }

    [Theory]
    [InlineData("not a cursor")]
    [InlineData("AAAA")]
    [InlineData("MTIz")]
    public void A_bad_cursor_is_refused(string before)
    {
        Assert.Equal(["before"], List(out _, before: before).Keys);
    }

    [Fact]
    public void Several_errors_are_all_reported()
    {
        var errors = List(out var query, site: "x", status: "y", limit: "0");

        Assert.Equal(["limit", "site", "status"], errors.Keys.Order());
        Assert.Null(query);
    }

    // ---- the cursor ----

    [Fact]
    public void A_cursor_round_trips()
    {
        var cursor = new ConsultationCursor(Moment.AddTicks(7), Site.Lan, "00000042");

        Assert.True(ConsultationCursor.TryDecode(cursor.Encode(), out var back));
        Assert.Equal(cursor, back);
    }

    [Fact]
    public void A_cursor_is_url_safe_text()
    {
        var text = new ConsultationCursor(Moment, Site.Lan, "99999999").Encode();

        Assert.Matches("^[A-Za-z0-9_-]+$", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("%%%")]
    public void Garbage_is_not_a_cursor(string text)
    {
        Assert.False(ConsultationCursor.TryDecode(text, out _));
    }

    [Theory]
    [InlineData("1.lan.1234567")]
    [InlineData("1.lan.123456789")]
    [InlineData("1.main.12345678")]
    [InlineData("x.lan.12345678")]
    [InlineData("-1.lan.12345678")]
    [InlineData("4000000000000000000.lan.12345678")]
    [InlineData("1.lan.12345678.extra")]
    [InlineData("1.lan.1234567a")]
    public void A_well_encoded_but_wrong_cursor_is_refused(string payload)
    {
        var text = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.False(ConsultationCursor.TryDecode(text, out _));
    }

    [Fact]
    public void A_cursor_with_padding_is_not_the_canonical_text_and_is_refused()
    {
        var text = new ConsultationCursor(Moment, Site.Lan, "12345678").Encode();

        Assert.False(ConsultationCursor.TryDecode(text + "=", out _));
    }

    // ---- the patch ----

    private static ValidationErrors Patch(out ConsultationPatch? patch, string? status = null, string? expected = "New", string? notes = null, bool withVersion = true) =>
        ConsultationPatchValidator.Validate(new ConsultationPatchInput(status, expected, notes, withVersion ? Moment : null), out patch);

    [Fact]
    public void A_status_move_is_read()
    {
        var errors = Patch(out var patch, status: "Contacted");

        Assert.True(errors.IsValid);
        Assert.Equal(new ConsultationPatch(ConsultationStatus.New, ConsultationStatus.Contacted, false, null, Moment), patch);
    }

    [Fact]
    public void The_version_the_admin_saw_is_required()
    {
        var errors = Patch(out var patch, status: "Contacted", withVersion: false);

        Assert.Equal(["expectedUpdatedAt"], errors.Keys);
        Assert.Null(patch);
    }

    [Fact]
    public void Notes_alone_are_a_change_of_notes()
    {
        var errors = Patch(out var patch, notes: "  Called back.\nWants Tuesday.  ");

        Assert.True(errors.IsValid);
        Assert.Equal(new ConsultationPatch(ConsultationStatus.New, null, true, "Called back.\nWants Tuesday.", Moment), patch);
    }

    [Fact]
    public void Blank_notes_clear_them()
    {
        Assert.True(Patch(out var patch, notes: "   ").IsValid);
        Assert.Equal(new ConsultationPatch(ConsultationStatus.New, null, true, null, Moment), patch);
    }

    [Fact]
    public void Notes_of_4000_characters_are_allowed_and_4001_are_not()
    {
        Assert.True(Patch(out _, notes: new string('n', 4000)).IsValid);
        Assert.Equal(["adminNotes"], Patch(out _, notes: new string('n', 4001)).Keys);
    }

    [Theory]
    [InlineData("a\0b")]
    [InlineData("a\u0007b")]
    public void Notes_with_control_characters_are_refused(string notes)
    {
        Assert.Equal(["adminNotes"], Patch(out _, notes: notes).Keys);
    }

    [Fact]
    public void Notes_with_half_a_surrogate_pair_are_refused()
    {
        Assert.Equal(["adminNotes"], Patch(out _, notes: new string('\udc00', 1) + " alone").Keys);
    }

    [Fact]
    public void Tabs_and_line_breaks_are_fine_in_notes()
    {
        Assert.True(Patch(out _, notes: "a\tb\r\nc").IsValid);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("Pending")]
    [InlineData("3")]
    [InlineData("")]
    [InlineData("Contacted ")]
    public void An_unknown_status_is_refused(string status)
    {
        Assert.Equal(["status"], Patch(out _, status: status, notes: "x").Keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("new")]
    [InlineData("2")]
    public void The_expected_status_is_required_and_exact(string? expected)
    {
        Assert.Equal(["expectedStatus"], Patch(out _, status: "Contacted", expected: expected).Keys);
    }

    [Fact]
    public void A_patch_that_changes_nothing_is_refused()
    {
        Assert.Equal(["body"], Patch(out var patch).Keys);
        Assert.Null(patch);
    }
}
