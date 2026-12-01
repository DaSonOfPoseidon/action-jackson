namespace ActionJackson.Core.Tests;

public class InvoiceRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Theory]
    [InlineData("INV-2026-0001", true)]
    [InlineData("INV-2026-9999", true)]
    [InlineData("INV-2026-10000", true)]
    [InlineData("INV-2026-999999", true)]
    [InlineData("INV-2026-1000000", false)]
    [InlineData("INV-2026-001", false)]
    [InlineData("INV-26-0001", false)]
    [InlineData("inv-2026-0001", false)]
    [InlineData("INV-2026-0001\n", false)]
    [InlineData(" INV-2026-0001", false)]
    [InlineData("12345678", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void An_invoice_number_has_one_shape(string? text, bool valid)
    {
        Assert.Equal(valid, InvoiceRules.IsNumber(text));
    }

    [Fact]
    public void The_number_year_is_the_Chicago_year_not_the_UTC_one()
    {
        // 23:30 on 31 December in Chicago (UTC-6) is 05:30 on 1 January in UTC.
        var chicagoNewYearsEve = new DateTimeOffset(2027, 1, 1, 5, 30, 0, TimeSpan.Zero);

        Assert.Equal(2026, InvoiceRules.NumberYear(chicagoNewYearsEve));
        Assert.Equal(2027, InvoiceRules.NumberYear(chicagoNewYearsEve.AddHours(1)));
    }

    [Theory]
    [InlineData(100.00, 0.00, 100.00)]
    [InlineData(100.00, 99.99, 0.01)]
    [InlineData(100.00, 100.00, 0.00)]
    public void The_balance_is_the_total_less_what_was_paid(double total, double paid, double balance)
    {
        Assert.Equal((decimal)balance, InvoiceRules.Balance((decimal)total, (decimal)paid));
    }

    [Theory]
    [InlineData(InvoiceStatus.Sent, 10, "2026-11-30", true)]
    [InlineData(InvoiceStatus.Overdue, 10, "2026-11-30", true)]
    [InlineData(InvoiceStatus.Sent, 10, "2026-12-01", false)]
    [InlineData(InvoiceStatus.Sent, 0, "2026-11-30", false)]
    [InlineData(InvoiceStatus.Sent, 10, null, false)]
    [InlineData(InvoiceStatus.Draft, 10, "2026-11-30", false)]
    [InlineData(InvoiceStatus.Paid, 10, "2026-11-30", false)]
    [InlineData(InvoiceStatus.Cancelled, 10, "2026-11-30", false)]
    public void Past_due_is_sent_or_overdue_with_a_balance_and_a_due_date_behind_today(
        InvoiceStatus status,
        int balance,
        string? due,
        bool pastDue)
    {
        var dueOn = due is null ? (DateOnly?)null : DateOnly.Parse(due);

        Assert.Equal(pastDue, InvoiceRules.IsPastDue(status, balance, dueOn, Today));
    }

    [Theory]
    [InlineData(InvoiceStatus.Draft, false, true)]
    [InlineData(InvoiceStatus.Sent, true, true)]
    [InlineData(InvoiceStatus.Overdue, true, true)]
    [InlineData(InvoiceStatus.Paid, false, false)]
    [InlineData(InvoiceStatus.Cancelled, false, false)]
    public void A_payment_needs_sent_or_overdue_and_a_due_date_may_be_set_until_paid_or_cancelled(
        InvoiceStatus status,
        bool canRecordPayment,
        bool canEditDueDate)
    {
        Assert.Equal(canRecordPayment, InvoiceRules.CanRecordPayment(status));
        Assert.Equal(canEditDueDate, InvoiceRules.CanEditDueDate(status));
    }

    [Theory]
    [InlineData("2026-12-01", null)]
    [InlineData("2026-12-02", null)]
    [InlineData("2027-12-01", null)]
    [InlineData("2026-11-30", InvoiceRules.DueBeforeIssueSentence)]
    [InlineData("2027-12-02", InvoiceRules.DueTooFarSentence)]
    public void A_due_date_is_from_the_issue_date_to_365_days_after_it(string due, string? refusal)
    {
        Assert.Equal(refusal, InvoiceRules.DueDateRefusal(DateOnly.Parse(due), Today));
    }

    [Fact]
    public void A_leap_year_does_not_move_the_365_day_bound()
    {
        var issued = new DateOnly(2027, 12, 1);

        // 2028 is a leap year: 365 days after 2027-12-01 is 2028-11-30.
        Assert.Null(InvoiceRules.DueDateRefusal(new DateOnly(2028, 11, 30), issued));
        Assert.Equal(InvoiceRules.DueTooFarSentence, InvoiceRules.DueDateRefusal(new DateOnly(2028, 12, 1), issued));
    }

    [Theory]
    [InlineData("Cash", true)]
    [InlineData("BankTransfer", true)]
    [InlineData("cash", false)]
    [InlineData("Bank transfer", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_payment_method_is_one_of_the_enum_names(string? text, bool valid)
    {
        Assert.Equal(valid, InvoiceRules.TryParseMethod(text, out _));
    }
}
