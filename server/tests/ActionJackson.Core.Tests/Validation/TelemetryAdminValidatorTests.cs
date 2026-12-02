using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests;

public class TelemetryAdminValidatorTests
{
    // ---- the visits' query ----

    private static ValidationErrors Visits(string? site = null, string? from = "2026-11-01", string? to = "2026-11-30")
    {
        var errors = VisitsQueryValidator.Validate(site, from, to, out var query);
        Assert.Equal(errors.IsValid, query is not null);
        return errors;
    }

    [Fact]
    public void A_month_with_no_site_is_valid()
    {
        var errors = VisitsQueryValidator.Validate(null, "2026-11-01", "2026-11-30", out var query);

        Assert.True(errors.IsValid);
        Assert.Null(query!.Site);
        Assert.Equal(new DateOnly(2026, 11, 1), query.From);
        Assert.Equal(new DateOnly(2026, 11, 30), query.To);
    }

    [Theory]
    [InlineData("main", Site.Main)]
    [InlineData("lan", Site.Lan)]
    [InlineData("car", Site.Car)]
    [InlineData("dev", Site.Dev)]
    public void Each_of_the_four_public_sites_is_a_site_filter(string text, Site expected)
    {
        VisitsQueryValidator.Validate(text, "2026-11-01", "2026-11-01", out var query);

        Assert.Equal(expected, query!.Site);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("Lan")]
    [InlineData("LAN")]
    [InlineData("lan,car")]
    [InlineData(" lan")]
    public void A_site_that_is_not_one_of_the_four_in_lower_case_is_refused(string site)
    {
        Assert.Contains("site", Visits(site: site).Keys);
    }

    [Fact]
    public void A_blank_site_counts_as_absent()
    {
        Assert.True(Visits(site: " ").IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-1-5")]
    [InlineData("2026-11-01T00:00")]
    [InlineData("2026-02-30")]
    [InlineData("1999-12-31")]
    [InlineData("2100-01-01")]
    [InlineData("0001-01-01")]
    [InlineData("9999-12-31")]
    public void A_date_that_is_missing_malformed_or_out_of_range_is_a_400_on_its_own_name(string? bad)
    {
        Assert.Equal(["from"], Visits(from: bad).Keys);
        Assert.Equal(["to"], Visits(from: "2026-11-01", to: bad).Keys);
    }

    [Fact]
    public void One_day_is_valid_and_a_last_date_before_the_first_is_not()
    {
        Assert.True(Visits(from: "2026-11-05", to: "2026-11-05").IsValid);
        Assert.Equal(["to"], Visits(from: "2026-11-05", to: "2026-11-04").Keys);
    }

    [Fact]
    public void The_last_date_may_be_at_most_the_retention_days_after_the_first()
    {
        var first = new DateOnly(2026, 1, 1);
        Assert.Equal(183, VisitsQueryValidator.MaxRangeDays);

        Assert.True(Visits(from: "2026-01-01", to: first.AddDays(183).ToString("yyyy-MM-dd")).IsValid);
        Assert.Equal(["to"], Visits(from: "2026-01-01", to: first.AddDays(184).ToString("yyyy-MM-dd")).Keys);
    }

    [Fact]
    public void Every_error_is_found_at_once_and_no_query_is_built_from_a_bad_date()
    {
        var errors = VisitsQueryValidator.Validate("admin", "9999-12-31", "0001-01-01", out var query);

        Assert.Null(query);
        Assert.Equal(["from", "site", "to"], errors.Keys.Order(StringComparer.Ordinal));
    }

    // ---- the errors' query ----

    private static ValidationErrors Errors(
        string? source = null,
        string? site = null,
        string? q = null,
        string? limit = null,
        string? before = null)
    {
        var errors = ErrorListQueryValidator.Validate(source, site, q, limit, before, out var query);
        Assert.Equal(errors.IsValid, query is not null);
        return errors;
    }

    [Fact]
    public void An_empty_query_is_the_first_page_of_fifty_of_every_source()
    {
        var errors = ErrorListQueryValidator.Validate(null, null, null, null, null, out var query);

        Assert.True(errors.IsValid);
        Assert.Null(query!.Source);
        Assert.Null(query.Site);
        Assert.Null(query.Search);
        Assert.Equal(50, query.Limit);
        Assert.Null(query.Before);
    }

    [Theory]
    [InlineData("Api", ErrorSource.Api)]
    [InlineData("Browser", ErrorSource.Browser)]
    public void A_source_is_the_enums_name_exactly(string text, ErrorSource expected)
    {
        ErrorListQueryValidator.Validate(text, null, null, null, null, out var query);

        Assert.Equal(expected, query!.Source);
    }

    [Theory]
    [InlineData("api")]
    [InlineData("BROWSER")]
    [InlineData("Edge")]
    [InlineData("0")]
    [InlineData("Api,Browser")]
    [InlineData("nope")]
    public void Any_other_source_is_a_400(string source)
    {
        Assert.Equal(["source"], Errors(source: source).Keys);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("Lan")]
    public void A_site_is_one_of_the_four_in_lower_case(string site)
    {
        Assert.Equal(["site"], Errors(site: site).Keys);
        Assert.True(Errors(site: "dev").IsValid);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("ten")]
    [InlineData("1.5")]
    public void A_limit_outside_1_to_100_is_a_400(string limit)
    {
        Assert.Equal(["limit"], Errors(limit: limit).Keys);
    }

    [Fact]
    public void A_search_is_trimmed_and_limited()
    {
        ErrorListQueryValidator.Validate(null, null, "  boom ", null, null, out var query);

        Assert.Equal("boom", query!.Search);
        Assert.Equal(["q"], Errors(q: new string('a', 101)).Keys);
        Assert.Equal(["q"], Errors(q: "a\nb").Keys);
    }

    [Fact]
    public void A_cursor_round_trips_and_a_forged_one_is_a_400_on_before()
    {
        var at = new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.Zero).AddTicks(10);
        var text = new ErrorCursor(at, ErrorSource.Browser, 42).Encode();

        ErrorListQueryValidator.Validate(null, null, null, null, text, out var query);

        Assert.Equal(new ErrorCursor(at, ErrorSource.Browser, 42), query!.Before);
        Assert.Equal(["before"], Errors(before: "not a cursor").Keys);
        Assert.Equal(["before"], Errors(before: text + "A").Keys);
    }

    [Theory]
    [InlineData("1.Edge.5")]
    [InlineData("1.Api.0")]
    [InlineData("1.Api.-1")]
    [InlineData("01.Api.5")]
    [InlineData("1.Api.05")]
    [InlineData("1.api.5")]
    [InlineData("1.Api.5.6")]
    [InlineData("99999999999999999999.Api.5")]
    [InlineData("3155378976000000000.Api.5")]
    [InlineData("1.Api.99999999999999999999")]
    public void A_cursor_text_that_encode_would_never_write_is_refused(string payload)
    {
        var text = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.False(ErrorCursor.TryDecode(text, out _));
    }
}
