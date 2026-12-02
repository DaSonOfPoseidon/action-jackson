namespace ActionJackson.Core.Tests;

public class InvoiceWorkflowTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);
    private static readonly DateOnly Tomorrow = Today.AddDays(1);

    public static TheoryData<InvoiceStatus, InvoiceStatus> AllPairs()
    {
        var data = new TheoryData<InvoiceStatus, InvoiceStatus>();
        foreach (var from in Enum.GetValues<InvoiceStatus>())
        {
            foreach (var to in Enum.GetValues<InvoiceStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    // The rules, written out one by one rather than copied from the implementation.
    private static bool Expected(InvoiceStatus from, InvoiceStatus to, DateOnly? dueOn, bool hasPayments) =>
        (from, to) switch
        {
            (InvoiceStatus.Draft, InvoiceStatus.Sent) => dueOn is not null,
            (InvoiceStatus.Draft, InvoiceStatus.Cancelled) => !hasPayments,
            (InvoiceStatus.Sent, InvoiceStatus.Overdue) => dueOn is { } due && due < Today,
            (InvoiceStatus.Overdue, InvoiceStatus.Sent) => dueOn is { } due && due >= Today,
            (InvoiceStatus.Sent, InvoiceStatus.Cancelled) => !hasPayments,
            (InvoiceStatus.Overdue, InvoiceStatus.Cancelled) => !hasPayments,
            _ => false,
        };

    public static IEnumerable<object?[]> Situations()
    {
        foreach (var from in Enum.GetValues<InvoiceStatus>())
        {
            foreach (var to in Enum.GetValues<InvoiceStatus>())
            {
                foreach (var due in new DateOnly?[] { null, Yesterday, Today, Tomorrow })
                {
                    foreach (var payments in new[] { false, true })
                    {
                        yield return [from, to, due, payments];
                    }
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Situations))]
    public void Every_pair_with_every_due_date_and_payment_state_follows_the_rules(
        InvoiceStatus from,
        InvoiceStatus to,
        DateOnly? dueOn,
        bool hasPayments)
    {
        var move = InvoiceWorkflow.Check(from, to, dueOn, Today, hasPayments);

        Assert.Equal(Expected(from, to, dueOn, hasPayments), move.Allowed);
        Assert.Equal(move.Allowed, move.Sentence is null);
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Paid_is_never_chosen_by_hand(InvoiceStatus from, InvoiceStatus to)
    {
        if (to != InvoiceStatus.Paid)
        {
            return;
        }

        foreach (var due in new DateOnly?[] { null, Yesterday, Tomorrow })
        {
            var move = InvoiceWorkflow.Check(from, to, due, Today, hasPayments: true);

            Assert.Equal(InvoiceMoveRefusal.PaidByHand, move.Refusal);
            Assert.Equal(InvoiceWorkflow.PaidByHandSentence, move.Sentence);
        }
    }

    [Theory]
    [InlineData(InvoiceStatus.Paid)]
    [InlineData(InvoiceStatus.Cancelled)]
    public void Paid_and_cancelled_have_no_moves_by_hand(InvoiceStatus from)
    {
        foreach (var due in new DateOnly?[] { null, Yesterday, Tomorrow })
        {
            Assert.Empty(InvoiceWorkflow.AllowedFrom(from, due, Today, hasPayments: from == InvoiceStatus.Paid));
        }
    }

    [Fact]
    public void Nothing_goes_back_to_draft_and_a_status_never_moves_to_itself()
    {
        foreach (var from in Enum.GetValues<InvoiceStatus>())
        {
            Assert.DoesNotContain(InvoiceStatus.Draft, InvoiceWorkflow.AllowedFrom(from, Tomorrow, Today, false));
            Assert.DoesNotContain(from, InvoiceWorkflow.AllowedFrom(from, Tomorrow, Today, false));
        }
    }

    [Fact]
    public void A_draft_with_no_due_date_still_offers_sent_and_refuses_it_with_the_due_date_sentence()
    {
        Assert.Equal([InvoiceStatus.Sent, InvoiceStatus.Cancelled], InvoiceWorkflow.AllowedFrom(InvoiceStatus.Draft, null, Today, false));

        var move = InvoiceWorkflow.Check(InvoiceStatus.Draft, InvoiceStatus.Sent, null, Today, false);

        Assert.Equal(InvoiceMoveRefusal.NeedsDueDate, move.Refusal);
        Assert.Equal("Choose a due date.", move.Sentence);
    }

    [Fact]
    public void Sent_is_overdue_only_after_the_due_date_and_overdue_is_sent_again_only_from_today_on()
    {
        Assert.DoesNotContain(InvoiceStatus.Overdue, InvoiceWorkflow.AllowedFrom(InvoiceStatus.Sent, Today, Today, false));
        Assert.Contains(InvoiceStatus.Overdue, InvoiceWorkflow.AllowedFrom(InvoiceStatus.Sent, Yesterday, Today, false));
        Assert.DoesNotContain(InvoiceStatus.Sent, InvoiceWorkflow.AllowedFrom(InvoiceStatus.Overdue, Yesterday, Today, false));
        Assert.Contains(InvoiceStatus.Sent, InvoiceWorkflow.AllowedFrom(InvoiceStatus.Overdue, Today, Today, false));
        Assert.Equal(InvoiceMoveRefusal.NotYetDue, InvoiceWorkflow.Check(InvoiceStatus.Sent, InvoiceStatus.Overdue, Tomorrow, Today, false).Refusal);
        Assert.Equal(InvoiceMoveRefusal.PastDue, InvoiceWorkflow.Check(InvoiceStatus.Overdue, InvoiceStatus.Sent, Yesterday, Today, false).Refusal);
    }

    [Theory]
    [InlineData(InvoiceStatus.Sent)]
    [InlineData(InvoiceStatus.Overdue)]
    public void An_invoice_with_payments_cannot_be_cancelled(InvoiceStatus from)
    {
        var move = InvoiceWorkflow.Check(from, InvoiceStatus.Cancelled, Yesterday, Today, hasPayments: true);

        Assert.Equal(InvoiceMoveRefusal.HasPayments, move.Refusal);
        Assert.Equal("This invoice has payments. Remove them first.", move.Sentence);
        Assert.True(InvoiceWorkflow.Check(from, InvoiceStatus.Cancelled, Yesterday, Today, hasPayments: false).Allowed);
    }

    [Theory]
    [InlineData(null, InvoiceStatus.Sent)]
    [InlineData("2026-11-30", InvoiceStatus.Overdue)]
    [InlineData("2026-12-01", InvoiceStatus.Sent)]
    [InlineData("2026-12-02", InvoiceStatus.Sent)]
    public void Taking_a_payment_off_a_paid_invoice_goes_to_overdue_only_past_the_due_date(string? due, InvoiceStatus expected)
    {
        var dueOn = due is null ? (DateOnly?)null : DateOnly.Parse(due);

        Assert.Equal(expected, InvoiceWorkflow.SettledAfterRemoval(dueOn, Today));
    }

    [Theory]
    [InlineData("Draft", true)]
    [InlineData("Paid", true)]
    [InlineData("Cancelled", true)]
    [InlineData("draft", false)]
    [InlineData("PAID", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_accepts_only_the_enum_names(string? text, bool valid)
    {
        Assert.Equal(valid, InvoiceWorkflow.TryParse(text, out _));
    }
}
