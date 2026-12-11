using ActionJackson.Core.Booking;

namespace ActionJackson.Core.Tests.Booking;

// The availability query's parsing and answer, the one copy that the API's endpoint and the edge's offline answer share. The
// cases of the API's endpoint tests are repeated here against the Core function.
public class AvailabilityTests
{
    // Monday 2026-11-23 06:00 in Chicago (CST).
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Today = new(2026, 11, 23);

    private static readonly BookingForm Lan = SiteOptions.BookingFor(Site.Lan);

    private static readonly BookingForm Car = SiteOptions.BookingFor(Site.Car);

    private static AvailabilityParse Parse(string query, BookingForm? options = null, DateOnly? today = null)
    {
        var parsed = System.Web.HttpUtility.ParseQueryString(query);
        return Availability.Parse(
            name => parsed.GetValues(name)?.Select(value => (string?)value).ToArray() ?? [],
            today ?? Today,
            options ?? Lan);
    }

    private static BookingRules Rules(IEnumerable<BookedSlot>? booked = null, IEnumerable<DateOnly>? blackouts = null) =>
        new(
            [.. Enumerable.Range(0, 7).Select(day => new OpeningRule(day, new TimeOnly(8, 0), new TimeOnly(18, 0), 60))],
            (blackouts ?? []).ToHashSet(),
            booked?.ToList() ?? [],
            Now,
            90);

    [Fact]
    public void A_valid_query_is_read_and_the_range_starts_at_today()
    {
        var parsed = Parse("from=2026-11-20&to=2026-11-25&kind=survey");

        var query = parsed.Query!;
        Assert.True(parsed.Errors.IsValid);
        Assert.Equal(Today, query.First);
        Assert.Equal(new DateOnly(2026, 11, 25), query.Last);
        Assert.Equal("survey", query.Kind);
        Assert.Equal(TimeSpan.FromHours(2), query.Duration);
        Assert.False(query.IsEmpty);
    }

    [Fact]
    public void A_range_that_ended_before_today_is_valid_and_empty()
    {
        var query = Parse("from=2026-11-01&to=2026-11-10&kind=survey").Query!;

        Assert.True(query.IsEmpty);
        Assert.Empty(Availability.Answer(Rules(), query).Days);
    }

    [Theory]
    [InlineData("2027-02-21", "2027-02-21", true)]
    [InlineData("2027-02-21", "2027-02-22", false)]
    [InlineData("2027-02-22", "2027-02-22", false)]
    public void The_window_is_counted_from_the_date_it_is_given(string from, string to, bool valid)
    {
        // 90 days after 2026-11-23 is 2027-02-21.
        var parsed = Parse($"from={from}&to={to}&kind=survey");

        Assert.Equal(valid, parsed.Errors.IsValid);
        Assert.Equal(valid, parsed.Query is not null);
    }

    [Fact]
    public void A_range_of_31_days_is_fine_and_32_is_refused_on_to()
    {
        Assert.True(Parse("from=2027-01-04&to=2027-02-03&kind=survey").Errors.IsValid);
        Assert.Contains("to", Parse("from=2027-01-04&to=2027-02-04&kind=survey").Errors.Keys);
    }

    [Theory]
    [InlineData("from=2026-11-24&to=2026-11-25", "kind")]
    [InlineData("from=2026-11-24&to=2026-11-25&kind=haircut", "kind")]
    [InlineData("from=2026-11-24&to=2026-11-25&kind=Survey", "kind")]
    [InlineData("from=2026-11-24&to=2026-11-25&kind=", "kind")]
    [InlineData("from=2026-11-24&to=2026-11-25&kind=survey&kind=survey", "kind")]
    [InlineData("to=2026-11-25&kind=survey", "from")]
    [InlineData("from=2026-11-24&kind=survey", "to")]
    [InlineData("from=2026-11-25&to=2026-11-24&kind=survey", "to")]
    [InlineData("from=2026-13-01&to=2026-11-24&kind=survey", "from")]
    [InlineData("from=2026-11-24&to=tomorrow&kind=survey", "to")]
    [InlineData("from=0001-01-01&to=2026-11-24&kind=survey", "to")]
    [InlineData("from=2026-11-24&to=9999-12-31&kind=survey", "to")]
    [InlineData("from=2026-11-24&to=2026-11-24&kind=drops-only-install&durationMinutes=59", "durationMinutes")]
    [InlineData("from=2026-11-24&to=2026-11-24&kind=drops-only-install&durationMinutes=721", "durationMinutes")]
    [InlineData("from=2026-11-24&to=2026-11-24&kind=drops-only-install&durationMinutes=abc", "durationMinutes")]
    [InlineData("from=2026-11-24&to=2026-11-24&kind=drops-only-install&durationMinutes=", "durationMinutes")]
    [InlineData("from=2026-11-24&to=2026-11-24&kind=drops-only-install&durationMinutes=60&durationMinutes=61", "durationMinutes")]
    [InlineData("from=2026-11-24&to=2026-11-24&kind=survey&durationMinutes=120", "durationMinutes")]
    [InlineData("from=2026-11-24&from=2026-11-25&to=2026-11-25&kind=survey", "from")]
    public void A_bad_query_is_refused_on_the_field_it_is_about(string query, string key)
    {
        var parsed = Parse(query);

        Assert.Null(parsed.Query);
        Assert.Contains(key, parsed.Errors.Keys);
    }

    [Fact]
    public void The_ends_of_the_calendar_are_checked_before_any_arithmetic_is_done_with_them()
    {
        // 0001-01-01 and 9999-12-31 are dates that exist: the first is a range before today (empty), the second beyond the window.
        Assert.True(Parse("from=0001-01-01&to=0001-01-02&kind=survey").Query!.IsEmpty);
        Assert.Contains("from", Parse("from=9999-12-31&to=9999-12-31&kind=survey").Errors.Keys);
    }

    [Fact]
    public void A_missing_kind_is_refused_on_kind_and_never_reaches_the_rules()
    {
        var parsed = Parse("from=2026-11-24&to=2026-11-25");

        Assert.Null(parsed.Query);
        Assert.Equal(["kind"], parsed.Errors.Keys);
        Assert.Equal("kind is required.", parsed.Errors.ToDictionary()["kind"].Single());
    }

    [Fact]
    public void No_query_at_all_lists_every_required_value()
    {
        var parsed = Parse(string.Empty);

        Assert.Equal(["from", "to", "kind"], parsed.Errors.Keys);
    }

    [Fact]
    public void A_duration_is_rounded_up_to_the_hour_and_a_car_install_takes_one_too()
    {
        Assert.Equal(TimeSpan.FromHours(2), Parse("from=2026-11-24&to=2026-11-24&kind=drops-only-install&durationMinutes=61").Query!.Duration);
        Assert.Equal(TimeSpan.FromHours(2), Parse("from=2026-11-24&to=2026-11-24&kind=drops-only-install").Query!.Duration);
        Assert.Equal(TimeSpan.FromHours(3), Parse("from=2026-11-24&to=2026-11-24&kind=car-install&durationMinutes=180", Car).Query!.Duration);
        Assert.Equal(TimeSpan.FromHours(1), Parse("from=2026-11-24&to=2026-11-24&kind=car-consult", Car).Query!.Duration);
        Assert.Contains("kind", Parse("from=2026-11-24&to=2026-11-24&kind=survey", Car).Errors.Keys);
    }

    [Fact]
    public void The_answer_lists_every_date_with_the_open_starts_and_the_time_zone()
    {
        var query = Parse("from=2026-11-24&to=2026-11-26&kind=survey").Query!;
        var date = new DateOnly(2026, 11, 25);
        var booked = new BookedSlot(BusinessTime.ToInstant(date, new TimeOnly(11, 0)), BusinessTime.ToInstant(date, new TimeOnly(13, 0)), BookingKinds.Survey);

        var answer = Availability.Answer(Rules([booked], [new DateOnly(2026, 11, 26)]), query);

        Assert.Equal("America/Chicago", answer.TimeZone);
        Assert.Equal(["2026-11-24", "2026-11-25", "2026-11-26"], answer.Days.Select(day => day.Date));
        Assert.Equal(11, answer.Days[0].Starts.Count);
        Assert.Equal(["08:00", "09:00", "13:00", "14:00", "15:00", "16:00", "17:00", "18:00"], answer.Days[1].Starts);
        Assert.Empty(answer.Days[2].Starts);
    }

    [Fact]
    public void The_longest_booking_is_the_whole_home_install_on_lan_and_an_eight_hour_install_on_car()
    {
        Assert.Equal(TimeSpan.FromHours(12), Availability.LongestBooking(Lan));
        Assert.Equal(TimeSpan.FromHours(8), Availability.LongestBooking(Car));
    }
}
