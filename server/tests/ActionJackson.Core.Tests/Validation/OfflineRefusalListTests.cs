using ActionJackson.Core;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

// GET /api/admin/offline-refusals: the checked query and its cursor (newest received first, then site, then id high to low).
public class OfflineRefusalListTests
{
    private static readonly DateTimeOffset Moment = new(2026, 12, 14, 18, 30, 0, TimeSpan.Zero);
    private static readonly Guid Id = Guid.Parse("0193f5a0-1b2c-7d3e-8f40-516273849a0b");

    private static ValidationErrors List(out OfflineRefusalListQuery? query, string? site = null, string? limit = null, string? before = null) =>
        OfflineRefusalListQueryValidator.Validate(site, limit, before, out query);

    [Fact]
    public void No_parameters_are_both_sites_and_the_default_limit()
    {
        Assert.True(List(out var query).IsValid);

        Assert.Null(query!.Site);
        Assert.Equal(50, query.Limit);
        Assert.Null(query.Before);
    }

    [Fact]
    public void Blank_parameters_count_as_absent()
    {
        Assert.True(List(out var query, site: " ", limit: "", before: "  ").IsValid);
        Assert.Equal(new OfflineRefusalListQuery(null, 50, null), query);
    }

    [Theory]
    [InlineData("lan")]
    [InlineData("car")]
    public void A_site_is_exactly_lan_or_car(string site)
    {
        Assert.True(List(out var query, site: site).IsValid);
        Assert.Equal(site, query!.Site!.Value.Schema());
    }

    [Theory]
    [InlineData("LAN")]
    [InlineData("main")]
    [InlineData("lan,car")]
    [InlineData("admin")]
    public void Any_other_site_is_refused(string site) => Assert.Equal(["site"], List(out _, site: site).Keys);

    [Theory]
    [InlineData("1", 1)]
    [InlineData("100", 100)]
    [InlineData("050", 50)]
    public void A_limit_from_1_to_100_is_taken(string limit, int expected)
    {
        Assert.True(List(out var query, limit: limit).IsValid);
        Assert.Equal(expected, query!.Limit);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("1e1")]
    [InlineData("9999999999")]
    public void Any_other_limit_is_refused(string limit) => Assert.Equal(["limit"], List(out _, limit: limit).Keys);

    [Fact]
    public void A_cursor_round_trips()
    {
        var cursor = new OfflineRefusalCursor(Moment.AddTicks(7), Site.Car, Id);

        Assert.True(OfflineRefusalCursor.TryDecode(cursor.Encode(), out var back));
        Assert.Equal(cursor, back);
        Assert.Matches("^[A-Za-z0-9_-]+$", cursor.Encode());
        Assert.True(List(out var query, before: cursor.Encode()).IsValid);
        Assert.Equal(cursor, query!.Before);
    }

    [Theory]
    [InlineData("")]
    [InlineData("%%%")]
    [InlineData("not a cursor")]
    [InlineData("AAAA")]
    public void Garbage_is_not_a_cursor(string text)
    {
        Assert.False(OfflineRefusalCursor.TryDecode(text, out _));
        if (text.Trim().Length > 0)
        {
            Assert.Equal(["before"], List(out _, before: text).Keys);
        }
    }

    [Theory]
    [InlineData("1.lan.0193f5a01b2c7d3e8f40516273849a0")]
    [InlineData("1.lan.0193f5a01b2c7d3e8f40516273849a0bb")]
    [InlineData("1.lan.0193F5A01B2C7D3E8F40516273849A0B")]
    [InlineData("1.lan.0193f5a0-1b2c-7d3e-8f40-516273849a0b")]
    [InlineData("1.main.0193f5a01b2c7d3e8f40516273849a0b")]
    [InlineData("x.lan.0193f5a01b2c7d3e8f40516273849a0b")]
    [InlineData("-1.lan.0193f5a01b2c7d3e8f40516273849a0b")]
    [InlineData("4000000000000000000.lan.0193f5a01b2c7d3e8f40516273849a0b")]
    [InlineData("01.lan.0193f5a01b2c7d3e8f40516273849a0b")]
    [InlineData("1.lan.0193f5a01b2c7d3e8f40516273849a0b.extra")]
    public void A_well_encoded_but_wrong_cursor_is_refused(string payload)
    {
        var text = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.False(OfflineRefusalCursor.TryDecode(text, out _));
    }

    [Fact]
    public void A_cursor_with_padding_is_not_the_canonical_text_and_is_refused()
    {
        var text = new OfflineRefusalCursor(Moment, Site.Lan, Id).Encode();

        Assert.False(OfflineRefusalCursor.TryDecode(text + "=", out _));
    }

    [Fact]
    public void A_consultation_cursor_is_not_a_refusal_cursor()
    {
        var text = new ConsultationCursor(Moment, Site.Lan, "12345678").Encode();

        Assert.False(OfflineRefusalCursor.TryDecode(text, out _));
    }

    [Fact]
    public void The_kinds_are_the_two_the_table_allows()
    {
        Assert.Equal(["consultation", "booking"], OfflineRefusalKinds.All);
    }
}
