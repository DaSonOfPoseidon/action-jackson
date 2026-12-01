namespace ActionJackson.Core.Tests;

public class QuoteWorkflowTests
{
    private static readonly QuoteStatus[] Line =
    [
        QuoteStatus.Pending,
        QuoteStatus.Reviewed,
        QuoteStatus.Approved,
        QuoteStatus.Completed,
    ];

    // Every pair of statuses, generated from the enum itself, so a status added later is covered (and its
    // missing rule shows up as a failure here).
    public static TheoryData<QuoteStatus, QuoteStatus> AllPairs()
    {
        var data = new TheoryData<QuoteStatus, QuoteStatus>();
        foreach (var from in Enum.GetValues<QuoteStatus>())
        {
            foreach (var to in Enum.GetValues<QuoteStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    // The rules, written out one by one rather than copied from the implementation.
    private static bool Expected(QuoteStatus from, QuoteStatus to)
    {
        if (from == to || from == QuoteStatus.Completed)
        {
            return false;
        }

        if (from == QuoteStatus.Rejected)
        {
            return to == QuoteStatus.Pending;
        }

        if (to == QuoteStatus.Rejected)
        {
            return from is QuoteStatus.Pending or QuoteStatus.Reviewed or QuoteStatus.Approved;
        }

        var f = Array.IndexOf(Line, from);
        var t = Array.IndexOf(Line, to);
        return t > f || t == f - 1;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Every_pair_follows_the_rules(QuoteStatus from, QuoteStatus to)
    {
        Assert.Equal(Expected(from, to), QuoteWorkflow.IsAllowed(from, to));
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void AllowedFrom_lists_exactly_the_allowed_targets(QuoteStatus from, QuoteStatus to)
    {
        Assert.Equal(QuoteWorkflow.IsAllowed(from, to), QuoteWorkflow.AllowedFrom(from).Contains(to));
    }

    [Fact]
    public void Completed_is_terminal()
    {
        Assert.Empty(QuoteWorkflow.AllowedFrom(QuoteStatus.Completed));
    }

    [Fact]
    public void Rejected_can_only_be_reopened_as_pending()
    {
        Assert.Equal([QuoteStatus.Pending], QuoteWorkflow.AllowedFrom(QuoteStatus.Rejected));
    }

    [Fact]
    public void Pending_can_skip_forward_and_be_rejected_but_not_go_back()
    {
        Assert.Equal(
            [QuoteStatus.Reviewed, QuoteStatus.Approved, QuoteStatus.Rejected, QuoteStatus.Completed],
            QuoteWorkflow.AllowedFrom(QuoteStatus.Pending));
    }

    [Fact]
    public void Approved_can_step_back_one_but_not_two()
    {
        var allowed = QuoteWorkflow.AllowedFrom(QuoteStatus.Approved);

        Assert.Contains(QuoteStatus.Reviewed, allowed);
        Assert.DoesNotContain(QuoteStatus.Pending, allowed);
    }

    [Fact]
    public void A_status_never_moves_to_itself()
    {
        foreach (var status in Enum.GetValues<QuoteStatus>())
        {
            Assert.DoesNotContain(status, QuoteWorkflow.AllowedFrom(status));
        }
    }

    [Theory]
    [InlineData(QuoteStatus.Pending, true)]
    [InlineData(QuoteStatus.Reviewed, true)]
    [InlineData(QuoteStatus.Approved, false)]
    [InlineData(QuoteStatus.Rejected, false)]
    [InlineData(QuoteStatus.Completed, false)]
    public void Lines_may_be_edited_only_before_the_customer_agrees(QuoteStatus status, bool editable)
    {
        Assert.Equal(editable, QuoteWorkflow.CanEditLines(status));
    }

    [Theory]
    [InlineData("Pending", true)]
    [InlineData("Rejected", true)]
    [InlineData("pending", false)]
    [InlineData("PENDING", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_accepts_only_the_enum_names(string? text, bool valid)
    {
        Assert.Equal(valid, QuoteWorkflow.TryParse(text, out _));
    }
}
