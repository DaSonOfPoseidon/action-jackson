using ActionJackson.Core.Booking;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests;

public class AppointmentAdminValidatorTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);

    // ---- the list's query ----

    private static ValidationErrors List(
        string? site = null,
        string? status = null,
        string? q = null,
        string? from = "2026-11-30",
        string? to = "2026-12-06")
    {
        var errors = AppointmentListQueryValidator.Validate(site, status, q, from, to, out var query);
        Assert.Equal(errors.IsValid, query is not null);
        return errors;
    }

    [Fact]
    public void A_week_with_no_other_filter_is_valid()
    {
        var errors = AppointmentListQueryValidator.Validate(null, null, null, "2026-11-30", "2026-12-06", out var query);

        Assert.True(errors.IsValid);
        Assert.Null(query!.Site);
        Assert.Null(query.Status);
        Assert.Null(query.Search);
        Assert.Equal(new DateOnly(2026, 11, 30), query.From);
        Assert.Equal(new DateOnly(2026, 12, 6), query.To);
    }

    [Fact]
    public void Every_filter_is_read_exactly()
    {
        var errors = AppointmentListQueryValidator.Validate("car", "NoShow", "  smith ", "2026-11-30", "2026-11-30", out var query);

        Assert.True(errors.IsValid);
        Assert.Equal(Site.Car, query!.Site);
        Assert.Equal(AppointmentStatus.NoShow, query.Status);
        Assert.Equal("smith", query.Search);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("LAN")]
    [InlineData("lan,car")]
    [InlineData(" lan")]
    public void A_site_that_is_not_lan_or_car_is_refused(string site) =>
        Assert.Contains("site", List(site: site).Keys);

    [Theory]
    [InlineData("scheduled")]
    [InlineData("No-Show")]
    [InlineData("7")]
    [InlineData("Done")]
    public void A_status_that_is_not_an_enum_name_is_refused(string status) =>
        Assert.Contains("status", List(status: status).Keys);

    [Theory]
    [InlineData(null, "2026-12-06")]
    [InlineData("2026-11-30", null)]
    [InlineData("", "")]
    [InlineData("2026-1-30", "2026-12-06")]
    [InlineData("2026-11-30", "12/06/2026")]
    [InlineData("2026-02-30", "2026-03-02")]
    [InlineData("2026-11-30T00:00", "2026-12-06")]
    public void Both_dates_are_required_and_exactly_shaped(string? from, string? to) =>
        Assert.False(List(from: from, to: to).IsValid);

    [Fact]
    public void The_end_is_not_before_the_start()
    {
        Assert.Contains("to", List(from: "2026-12-06", to: "2026-11-30").Keys);
    }

    [Fact]
    public void The_range_is_at_most_62_days_after_the_start()
    {
        Assert.True(List(from: "2026-11-01", to: "2027-01-02").IsValid);
        Assert.Contains("to", List(from: "2026-11-01", to: "2027-01-03").Keys);
    }

    [Theory]
    [InlineData("0001-01-01", "0001-01-07")]
    [InlineData("9999-12-25", "9999-12-31")]
    [InlineData("1999-12-31", "2000-01-02")]
    [InlineData("2099-12-30", "2100-01-01")]
    public void Dates_at_the_ends_of_the_calendar_are_refused_before_any_arithmetic(string from, string to) =>
        Assert.False(List(from: from, to: to).IsValid);

    [Fact]
    public void The_search_is_trimmed_single_line_and_at_most_100_characters()
    {
        Assert.True(List(q: new string('a', 100)).IsValid);
        Assert.Contains("q", List(q: new string('a', 101)).Keys);
        Assert.Contains("q", List(q: "a\nb").Keys);
    }

    // ---- the patch ----

    private static readonly DateTimeOffset Version = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static ValidationErrors Patch(AppointmentPatchInput? input) =>
        AppointmentPatchValidator.Validate(input, out _);

    private static AppointmentPatchInput Input(
        string? status = null,
        string? notes = null,
        string? date = null,
        string? time = null,
        string? expectedStatus = "Scheduled",
        DateTimeOffset? version = null) =>
        new(status, expectedStatus, notes, date, time, version ?? Version);

    [Fact]
    public void A_status_move_is_checked_against_the_enum_and_the_version_is_required()
    {
        var errors = AppointmentPatchValidator.Validate(Input(status: "Confirmed"), out var patch);

        Assert.True(errors.IsValid);
        Assert.Equal(AppointmentStatus.Scheduled, patch!.Expected);
        Assert.Equal(AppointmentStatus.Confirmed, patch.To);
        Assert.False(patch.SetNotes);
        Assert.Null(patch.Reschedule);
        Assert.Equal(Version, patch.ExpectedUpdatedAt);
    }

    [Fact]
    public void A_missing_or_misspelt_expectation_is_refused()
    {
        Assert.Contains("expectedStatus", Patch(Input(status: "Confirmed", expectedStatus: null)).Keys);
        Assert.Contains("expectedStatus", Patch(Input(status: "Confirmed", expectedStatus: "scheduled")).Keys);
        Assert.Contains("expectedUpdatedAt", Patch(new AppointmentPatchInput("Confirmed", "Scheduled", null, null, null, null)).Keys);
        Assert.Contains("body", Patch(null).Keys);
    }

    [Fact]
    public void A_patch_status_that_is_not_an_enum_name_is_refused()
    {
        Assert.Contains("status", Patch(Input(status: "confirmed")).Keys);
        Assert.Contains("status", Patch(Input(status: "Rescheduled")).Keys);
    }

    [Fact]
    public void Notes_blank_clear_and_absent_leave()
    {
        AppointmentPatchValidator.Validate(Input(notes: "  call first  "), out var set);
        Assert.True(set!.SetNotes);
        Assert.Equal("call first", set.Notes);

        AppointmentPatchValidator.Validate(Input(notes: "   "), out var cleared);
        Assert.True(cleared!.SetNotes);
        Assert.Null(cleared.Notes);
    }

    [Fact]
    public void Notes_are_at_most_4000_characters_and_have_no_control_characters()
    {
        Assert.True(Patch(Input(notes: new string('a', 4000))).IsValid);
        Assert.Contains("notes", Patch(Input(notes: new string('a', 4001))).Keys);
        Assert.Contains("notes", Patch(Input(notes: "a\u0000b")).Keys);
    }

    [Fact]
    public void A_date_and_a_time_come_together()
    {
        Assert.Contains("time", Patch(Input(date: "2026-12-01")).Keys);
        Assert.Contains("date", Patch(Input(time: "09:00")).Keys);

        var errors = AppointmentPatchValidator.Validate(Input(date: "2026-12-01", time: "09:00"), out var patch);
        Assert.True(errors.IsValid);
        Assert.Equal(new DateOnly(2026, 12, 1), patch!.Reschedule!.Date);
        Assert.Equal(new TimeOnly(9, 0), patch.Reschedule.Time);
        Assert.Equal(BusinessTime.ToInstant(new DateOnly(2026, 12, 1), new TimeOnly(9, 0)), patch.Reschedule.StartsAt);
    }

    [Theory]
    [InlineData("2026-12-1", "09:00")]
    [InlineData("2026-12-01", "9:00")]
    [InlineData("2026-12-01", "09:00:00")]
    [InlineData("2026-12-01", "25:00")]
    [InlineData("0001-01-01", "09:00")]
    [InlineData("9999-12-31", "09:00")]
    [InlineData("2026-03-08", "02:30")]
    [InlineData("2026-11-01", "01:30")]
    public void A_bad_date_or_a_local_time_that_is_not_one_instant_is_refused(string date, string time) =>
        Assert.False(Patch(Input(date: date, time: time)).IsValid);

    [Fact]
    public void A_patch_that_asks_for_nothing_is_refused()
    {
        Assert.Contains("body", Patch(Input()).Keys);
    }

    // ---- the opening rules ----

    private static RuleInput Rule(int? day = 1, string? opens = "08:00", string? closes = "18:00", int? slot = 60) =>
        new(day, opens, closes, slot);

    private static ValidationErrors Rules(params RuleInput?[] rules) =>
        AvailabilityRulesValidator.Validate(new AvailabilityRulesInput([.. rules], "abc"), out _);

    [Fact]
    public void Valid_rules_are_returned_checked_with_the_version_they_replace()
    {
        var errors = AvailabilityRulesValidator.Validate(
            new AvailabilityRulesInput([Rule(2, "09:00", "17:00", 30), Rule(1)], "abc"),
            out var set);

        Assert.True(errors.IsValid);
        Assert.Equal("abc", set!.ExpectedVersion);
        Assert.Equal(
            [new OpeningRule(1, new TimeOnly(8, 0), new TimeOnly(18, 0), 60), new OpeningRule(2, new TimeOnly(9, 0), new TimeOnly(17, 0), 30)],
            set.Rules);
    }

    [Fact]
    public void An_empty_or_missing_set_is_refused()
    {
        Assert.Contains("rules", Rules().Keys);
        Assert.Contains("rules", AvailabilityRulesValidator.Validate(new AvailabilityRulesInput(null, "abc"), out _).Keys);
        Assert.Contains("body", AvailabilityRulesValidator.Validate(null, out _).Keys);
    }

    [Fact]
    public void The_version_the_admin_saw_is_required()
    {
        Assert.Contains(
            "expectedVersion",
            AvailabilityRulesValidator.Validate(new AvailabilityRulesInput([Rule()], null), out _).Keys);
        Assert.Contains(
            "expectedVersion",
            AvailabilityRulesValidator.Validate(new AvailabilityRulesInput([Rule()], " "), out _).Keys);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(7)]
    [InlineData(null)]
    public void A_day_is_0_to_6(int? day) => Assert.Contains("rules[0].dayOfWeek", Rules(Rule(day: day)).Keys);

    [Theory]
    [InlineData("8:00")]
    [InlineData("24:00")]
    [InlineData("08:00:00")]
    [InlineData("noon")]
    [InlineData(null)]
    public void The_opening_time_is_HH_mm(string? opens) => Assert.Contains("rules[0].opens", Rules(Rule(opens: opens)).Keys);

    [Fact]
    public void The_day_closes_after_it_opens()
    {
        Assert.Contains("rules[0].closes", Rules(Rule(opens: "18:00", closes: "18:00")).Keys);
        Assert.Contains("rules[0].closes", Rules(Rule(opens: "18:00", closes: "08:00")).Keys);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(241)]
    [InlineData(0)]
    [InlineData(-60)]
    [InlineData(null)]
    public void The_step_is_15_to_240_minutes(int? slot) => Assert.Contains("rules[0].slotMinutes", Rules(Rule(slot: slot)).Keys);

    [Theory]
    [InlineData(15)]
    [InlineData(240)]
    public void The_ends_of_the_step_range_are_valid(int slot) => Assert.True(Rules(Rule(slot: slot)).IsValid);

    [Fact]
    public void A_day_has_at_most_one_rule()
    {
        Assert.Contains("rules[1].dayOfWeek", Rules(Rule(1), Rule(1, "09:00", "10:00")).Keys);
    }

    [Fact]
    public void A_null_rule_is_refused_not_thrown_on()
    {
        Assert.Contains("rules[0]", Rules((RuleInput?)null).Keys);
    }

    [Fact]
    public void At_most_seven_rules_are_read()
    {
        var eight = Enumerable.Range(0, 8).Select(day => Rule(day % 7)).ToArray();

        Assert.Contains("rules", Rules(eight).Keys);
    }

    [Fact]
    public void The_version_is_the_same_for_the_same_rules_in_any_order_and_differs_for_any_change()
    {
        var a = new OpeningRule(1, new TimeOnly(8, 0), new TimeOnly(18, 0), 60);
        var b = new OpeningRule(2, new TimeOnly(9, 0), new TimeOnly(17, 0), 30);

        Assert.Equal(AvailabilityVersion.Of([a, b]), AvailabilityVersion.Of([b, a]));
        Assert.NotEqual(AvailabilityVersion.Of([a, b]), AvailabilityVersion.Of([a]));
        Assert.NotEqual(AvailabilityVersion.Of([a]), AvailabilityVersion.Of([a with { SlotMinutes = 30 }]));
        Assert.NotEqual(AvailabilityVersion.Of([a]), AvailabilityVersion.Of([a with { Closes = new TimeOnly(18, 15) }]));

        // The parts are separated: 1|08:00|18:00|60 and 10|... must not collide with a shifted split.
        Assert.NotEqual(
            AvailabilityVersion.Of([new OpeningRule(1, new TimeOnly(8, 0), new TimeOnly(18, 0), 60)]),
            AvailabilityVersion.Of([new OpeningRule(1, new TimeOnly(8, 0), new TimeOnly(18, 0), 6)]));
        Assert.Matches("^[0-9a-f]{64}$", AvailabilityVersion.Of([a]));
    }

    // ---- a blackout date ----

    private static ValidationErrors Blackout(string? date, string? reason, out BlackoutRequest? request) =>
        BlackoutValidator.Validate(new BlackoutInput(date, reason), Today, out request);

    [Fact]
    public void A_blackout_is_a_date_from_today_on_and_an_optional_reason()
    {
        var errors = Blackout("2026-12-25", "  Christmas ", out var request);

        Assert.True(errors.IsValid);
        Assert.Equal(new DateOnly(2026, 12, 25), request!.Date);
        Assert.Equal("Christmas", request.Reason);

        Assert.True(Blackout("2026-11-30", null, out var today).IsValid);
        Assert.Equal(string.Empty, today!.Reason);
    }

    [Theory]
    [InlineData("2026-11-29")]
    [InlineData("0001-01-01")]
    [InlineData("2100-01-01")]
    [InlineData("9999-12-31")]
    [InlineData("12/25/2026")]
    [InlineData("2026-13-01")]
    [InlineData("")]
    [InlineData(null)]
    public void A_past_or_unreadable_or_out_of_range_date_is_refused(string? date)
    {
        Assert.Contains("date", Blackout(date, null, out var request).Keys);
        Assert.Null(request);
    }

    [Fact]
    public void The_reason_is_one_line_of_at_most_200_characters()
    {
        Assert.True(Blackout("2026-12-25", new string('a', 200), out _).IsValid);
        Assert.Contains("reason", Blackout("2026-12-25", new string('a', 201), out _).Keys);
        Assert.Contains("reason", Blackout("2026-12-25", "a\nb", out _).Keys);
    }

    [Fact]
    public void A_missing_blackout_body_is_refused()
    {
        var errors = BlackoutValidator.Validate(null, Today, out var request);

        Assert.False(errors.IsValid);
        Assert.Null(request);
    }
}
