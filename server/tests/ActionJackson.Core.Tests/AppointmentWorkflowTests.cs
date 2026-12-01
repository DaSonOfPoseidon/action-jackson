namespace ActionJackson.Core.Tests;

public class AppointmentWorkflowTests
{
    private static readonly AppointmentStatus[] Line =
    [
        AppointmentStatus.Scheduled,
        AppointmentStatus.Confirmed,
        AppointmentStatus.InProgress,
        AppointmentStatus.Completed,
    ];

    // Every pair of statuses, generated from the enum itself, so a status added later is covered (and its
    // missing rule shows up as a failure here).
    public static TheoryData<AppointmentStatus, AppointmentStatus> AllPairs()
    {
        var data = new TheoryData<AppointmentStatus, AppointmentStatus>();
        foreach (var from in Enum.GetValues<AppointmentStatus>())
        {
            foreach (var to in Enum.GetValues<AppointmentStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    // The rules, written out one by one rather than copied from the implementation.
    private static bool Expected(AppointmentStatus from, AppointmentStatus to)
    {
        if (from == to || from == AppointmentStatus.Completed)
        {
            return false;
        }

        switch (from)
        {
            case AppointmentStatus.NeedsReview:
                return to is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed or AppointmentStatus.Cancelled;
            case AppointmentStatus.Cancelled or AppointmentStatus.NoShow:
                return to == AppointmentStatus.Scheduled;
        }

        if (to == AppointmentStatus.NeedsReview)
        {
            return true;
        }

        if (to is AppointmentStatus.Cancelled or AppointmentStatus.NoShow)
        {
            return from is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed;
        }

        var f = Array.IndexOf(Line, from);
        var t = Array.IndexOf(Line, to);
        return t > f || t == f - 1;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Every_pair_follows_the_rules(AppointmentStatus from, AppointmentStatus to)
    {
        Assert.Equal(Expected(from, to), AppointmentWorkflow.IsAllowed(from, to));
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void AllowedFrom_lists_exactly_the_allowed_targets(AppointmentStatus from, AppointmentStatus to)
    {
        Assert.Equal(AppointmentWorkflow.IsAllowed(from, to), AppointmentWorkflow.AllowedFrom(from).Contains(to));
    }

    [Fact]
    public void Completed_is_terminal()
    {
        Assert.Empty(AppointmentWorkflow.AllowedFrom(AppointmentStatus.Completed));
    }

    [Fact]
    public void Cancelled_and_no_show_can_only_reopen_as_scheduled()
    {
        Assert.Equal([AppointmentStatus.Scheduled], AppointmentWorkflow.AllowedFrom(AppointmentStatus.Cancelled));
        Assert.Equal([AppointmentStatus.Scheduled], AppointmentWorkflow.AllowedFrom(AppointmentStatus.NoShow));
    }

    [Fact]
    public void Scheduled_can_skip_forward_cancel_miss_or_wait_for_review()
    {
        Assert.Equal(
            [
                AppointmentStatus.Confirmed,
                AppointmentStatus.InProgress,
                AppointmentStatus.Completed,
                AppointmentStatus.Cancelled,
                AppointmentStatus.NoShow,
                AppointmentStatus.NeedsReview,
            ],
            AppointmentWorkflow.AllowedFrom(AppointmentStatus.Scheduled));
    }

    [Fact]
    public void A_review_is_settled_as_scheduled_confirmed_or_cancelled()
    {
        Assert.Equal(
            [AppointmentStatus.Scheduled, AppointmentStatus.Confirmed, AppointmentStatus.Cancelled],
            AppointmentWorkflow.AllowedFrom(AppointmentStatus.NeedsReview));
    }

    [Fact]
    public void A_status_never_moves_to_itself()
    {
        foreach (var status in Enum.GetValues<AppointmentStatus>())
        {
            Assert.DoesNotContain(status, AppointmentWorkflow.AllowedFrom(status));
        }
    }

    [Theory]
    [InlineData("Scheduled", true)]
    [InlineData("NoShow", true)]
    [InlineData("NeedsReview", true)]
    [InlineData("scheduled", false)]
    [InlineData("No-Show", false)]
    [InlineData(" Scheduled", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_takes_exactly_the_enum_names(string? text, bool parsed)
    {
        Assert.Equal(parsed, AppointmentWorkflow.TryParse(text, out _));
    }

    [Theory]
    [InlineData(AppointmentStatus.Scheduled, true)]
    [InlineData(AppointmentStatus.Confirmed, true)]
    [InlineData(AppointmentStatus.NeedsReview, true)]
    [InlineData(AppointmentStatus.InProgress, false)]
    [InlineData(AppointmentStatus.Completed, false)]
    [InlineData(AppointmentStatus.Cancelled, false)]
    [InlineData(AppointmentStatus.NoShow, false)]
    public void Only_a_waiting_appointment_is_rescheduled(AppointmentStatus status, bool expected)
    {
        Assert.Equal(expected, AppointmentWorkflow.CanReschedule(status));
    }

    [Fact]
    public void Blocking_statuses_are_the_ones_that_hold_a_time()
    {
        Assert.True(AppointmentStatuses.IsBlocking(AppointmentStatus.Scheduled));
        Assert.True(AppointmentStatuses.IsBlocking(AppointmentStatus.InProgress));
        Assert.False(AppointmentStatuses.IsBlocking(AppointmentStatus.NeedsReview));
        Assert.False(AppointmentStatuses.IsBlocking(AppointmentStatus.Cancelled));
    }
}
