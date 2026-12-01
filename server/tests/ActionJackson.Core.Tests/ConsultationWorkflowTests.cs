namespace ActionJackson.Core.Tests;

public class ConsultationWorkflowTests
{
    private static readonly ConsultationStatus[] Line =
    [
        ConsultationStatus.New,
        ConsultationStatus.Contacted,
        ConsultationStatus.ConsultationScheduled,
        ConsultationStatus.Quoted,
        ConsultationStatus.Booked,
        ConsultationStatus.Completed,
    ];

    // Every pair of statuses, generated from the enum itself, so a status added later is covered (and its
    // missing rule shows up as a failure here).
    public static TheoryData<ConsultationStatus, ConsultationStatus> AllPairs()
    {
        var data = new TheoryData<ConsultationStatus, ConsultationStatus>();
        foreach (var from in Enum.GetValues<ConsultationStatus>())
        {
            foreach (var to in Enum.GetValues<ConsultationStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    // The rules, written out one by one rather than copied from the implementation.
    private static bool Expected(ConsultationStatus from, ConsultationStatus to)
    {
        if (from == to || from == ConsultationStatus.Completed)
        {
            return false;
        }

        if (from == ConsultationStatus.Closed)
        {
            return to == ConsultationStatus.New;
        }

        if (to == ConsultationStatus.Closed)
        {
            return true;
        }

        var f = Array.IndexOf(Line, from);
        var t = Array.IndexOf(Line, to);
        return t > f || t == f - 1;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Every_pair_follows_the_rules(ConsultationStatus from, ConsultationStatus to)
    {
        Assert.Equal(Expected(from, to), ConsultationWorkflow.IsAllowed(from, to));
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void AllowedFrom_lists_exactly_the_allowed_targets(ConsultationStatus from, ConsultationStatus to)
    {
        Assert.Equal(ConsultationWorkflow.IsAllowed(from, to), ConsultationWorkflow.AllowedFrom(from).Contains(to));
    }

    [Fact]
    public void Completed_is_terminal()
    {
        Assert.Empty(ConsultationWorkflow.AllowedFrom(ConsultationStatus.Completed));
    }

    [Fact]
    public void Closed_can_only_reopen_as_new()
    {
        Assert.Equal([ConsultationStatus.New], ConsultationWorkflow.AllowedFrom(ConsultationStatus.Closed));
    }

    [Fact]
    public void New_can_skip_forward_and_close_but_not_go_back()
    {
        Assert.Equal(
            [
                ConsultationStatus.Contacted,
                ConsultationStatus.ConsultationScheduled,
                ConsultationStatus.Quoted,
                ConsultationStatus.Booked,
                ConsultationStatus.Completed,
                ConsultationStatus.Closed,
            ],
            ConsultationWorkflow.AllowedFrom(ConsultationStatus.New));
    }

    [Fact]
    public void A_status_never_moves_to_itself()
    {
        foreach (var status in Enum.GetValues<ConsultationStatus>())
        {
            Assert.DoesNotContain(status, ConsultationWorkflow.AllowedFrom(status));
        }
    }
}
