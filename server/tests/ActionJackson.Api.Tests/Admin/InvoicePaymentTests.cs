using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// Payments recorded by hand: what one may be, what it does to the balance and the status, and how two of them race.
[Collection(InvoiceCollection.Name)]
public class InvoicePaymentTests(SharedAdminHost shared) : InvoiceTestBase(shared)
{
    private async Task<SeededInvoice> Sent(decimal total = 100m, DateOnly? due = null, InvoiceStatus status = InvoiceStatus.Sent) =>
        await SeedInvoice(Site.Lan, Token(), status, total, dueOn: due ?? Today.AddDays(10));

    // ---- recording ----

    [DbFact]
    public async Task A_partial_payment_lowers_the_balance_and_keeps_the_invoice_open()
    {
        var (session, email) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 40.25m, Date(Today.AddDays(-1)), "BankTransfer", "TRN 77", "wire"));

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal($"/api/admin/lan/invoices/{invoice.Number}", response.Headers.Location?.ToString());
        Assert.Equal("Sent", body.GetProperty("status").GetString());
        Assert.Equal(40.25m, Dec(body, "paid"));
        Assert.Equal(59.75m, Dec(body, "balance"));
        Assert.True(body.GetProperty("canRecordPayment").GetBoolean());
        var payment = Assert.Single(body.GetProperty("payments").EnumerateArray());
        Assert.Equal(40.25m, Dec(payment, "amount"));
        Assert.Equal(Date(Today.AddDays(-1)), payment.GetProperty("paidOn").GetString());
        Assert.Equal("BankTransfer", payment.GetProperty("method").GetString());
        Assert.Equal("TRN 77", payment.GetProperty("reference").GetString());
        Assert.Equal("wire", payment.GetProperty("note").GetString());
        Assert.True(body.GetProperty("updatedAt").GetDateTimeOffset() > invoice.UpdatedAt);

        var row = Assert.Single(await AuditFor(invoice.Number));
        Assert.Equal("payment-add", row.Action);
        Assert.Equal(email, row.Actor);
        var data = JsonNode.Parse(row.Data)!.AsObject();
        Assert.Equal(40.25m, data["amount"]!.GetValue<decimal>());
        Assert.Equal("BankTransfer", data["method"]!.GetValue<string>());
        Assert.Equal(59.75m, data["balance"]!.GetValue<decimal>());
        Assert.False(data["settled"]!.GetValue<bool>());
        Assert.DoesNotContain("TRN 77", row.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("wire", row.Data, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task A_payment_of_exactly_the_balance_makes_the_invoice_paid()
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent(total: 100m);
        using var first = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 99.99m));
        var version = (await Ok(first, HttpStatusCode.Created)).GetProperty("updatedAt").GetDateTimeOffset();

        using var last = await Pay(session, "lan", invoice.Number, Payment(version, 0.01m, method: "Cash"));

        var body = await Ok(last, HttpStatusCode.Created);
        Assert.Equal("Paid", body.GetProperty("status").GetString());
        Assert.Equal(100m, Dec(body, "paid"));
        Assert.Equal(0m, Dec(body, "balance"));
        Assert.False(body.GetProperty("canRecordPayment").GetBoolean());
        Assert.Empty(body.GetProperty("allowedStatuses").EnumerateArray());
        Assert.False(body.GetProperty("pastDue").GetBoolean());
        Assert.Equal(2, body.GetProperty("payments").GetArrayLength());
        Assert.Equal(InvoiceStatus.Paid, (await StoredInvoice(Site.Lan, invoice.Id)).Status);
        var audit = await AuditFor(invoice.Number);
        Assert.True(JsonNode.Parse(audit[^1].Data)!["settled"]!.GetValue<bool>());
    }

    [DbFact]
    public async Task An_overdue_invoice_takes_a_payment_and_a_whole_one_settles_it()
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent(total: 20m, due: Today.AddDays(-4), status: InvoiceStatus.Overdue);

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 20m));

        Assert.Equal("Paid", (await Ok(response, HttpStatusCode.Created)).GetProperty("status").GetString());
    }

    [DbTheory]
    [InlineData("0.01")]
    [InlineData("0.5")]
    [InlineData("100")]
    public async Task The_smallest_amount_and_the_whole_balance_are_accepted(string amount)
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [DbTheory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("10.005")]
    public async Task An_amount_that_is_not_dollars_and_cents_over_zero_is_a_400_on_amount_and_records_nothing(string amount)
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(["amount"], await ErrorKeys(response));
        Assert.Empty(await StoredPayments(Site.Lan, invoice.Id));
        Assert.Equal(invoice.UpdatedAt, (await StoredInvoice(Site.Lan, invoice.Id)).UpdatedAt);
    }

    [DbFact]
    public async Task More_than_the_balance_is_a_400_saying_the_balance_and_changes_nothing_not_even_the_version()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            InvoiceStatus.Sent,
            1234.50m,
            dueOn: Today.AddDays(5),
            payments: [Paid(234.50m)]);

        using var over = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1000.01m));
        using var max = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, Money.Max));

        Assert.Equal(["The payment is more than the balance of $1,000.00."], await ErrorsOf(over, "amount"));
        Assert.Equal(["The payment is more than the balance of $1,000.00."], await ErrorsOf(max, "amount"));
        Assert.Single(await StoredPayments(Site.Lan, invoice.Id));
        var stored = await StoredInvoice(Site.Lan, invoice.Id);
        Assert.Equal(invoice.UpdatedAt, stored.UpdatedAt);
        Assert.Equal(InvoiceStatus.Sent, stored.Status);
    }

    [DbFact]
    public async Task Money_max_is_accepted_as_an_amount_when_the_invoice_owes_it()
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent(total: Money.Max);

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, Money.Max));

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal("Paid", body.GetProperty("status").GetString());
        Assert.Equal(Money.Max, Dec(body, "paid"));
    }

    [DbTheory]
    [InlineData("2026-11-23", true)]
    [InlineData("2026-11-22", true)]
    [InlineData("2000-01-01", true)]
    [InlineData("2026-11-24", false)]
    [InlineData("1999-12-31", false)]
    [InlineData("2026-02-30", false)]
    [InlineData("2099-12-31", false)]
    [InlineData("0001-01-01", false)]
    [InlineData("11/23/2026", false)]
    public async Task The_payment_date_is_a_real_date_from_2000_to_Chicagos_today(string paidOn, bool allowed)
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1m, paidOn));

        if (allowed)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        else
        {
            Assert.Equal(["paidOn"], await ErrorKeys(response));
            Assert.Empty(await StoredPayments(Site.Lan, invoice.Id));
        }
    }

    // 23:30 on 23 November in Chicago is 05:30 on the 24th in UTC: the 23rd is still today and the 24th still tomorrow.
    // This test moves the host's clock and puts it back; the tests of a class run one after the other.
    [DbFact]
    public async Task Chicagos_date_not_UTCs_decides_what_today_is()
    {
        var start = host.Time.GetUtcNow();
        try
        {
            host.Time.Set(new DateTimeOffset(2026, 11, 24, 5, 30, 0, TimeSpan.Zero));
            var (session, _) = await SignedIn();
            var invoice = await Sent();

            using var tomorrow = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1m, "2026-11-24"));
            using var today = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1m, "2026-11-23"));

            Assert.Equal(["paidOn"], await ErrorKeys(tomorrow));
            Assert.Equal(HttpStatusCode.Created, today.StatusCode);
        }
        finally
        {
            host.Time.Set(start);
        }
    }

    [DbTheory]
    [InlineData("cash")]
    [InlineData("CASH")]
    [InlineData("Bank transfer")]
    [InlineData("Wire")]
    [InlineData("")]
    public async Task A_method_that_is_not_an_exact_name_is_a_400_on_method(string method)
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1m, method: method));

        Assert.Equal(["method"], await ErrorKeys(response));
    }

    [DbTheory]
    [InlineData(100, 500, true)]
    [InlineData(101, 500, false)]
    [InlineData(100, 501, false)]
    public async Task A_reference_is_at_most_100_and_a_note_at_most_500_characters(int reference, int note, bool allowed)
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1m, reference: new string('r', reference), note: new string('n', note)));

        Assert.Equal(allowed ? HttpStatusCode.Created : HttpStatusCode.BadRequest, response.StatusCode);
    }

    [DbFact]
    public async Task A_blank_reference_and_note_are_stored_as_null()
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1m, reference: "   ", note: ""));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = Assert.Single(await StoredPayments(Site.Lan, invoice.Id));
        Assert.Null(stored.Reference);
        Assert.Null(stored.Note);
    }

    [DbTheory]
    [InlineData(InvoiceStatus.Draft, "Send the invoice before recording a payment.")]
    [InlineData(InvoiceStatus.Paid, "This invoice is already paid.")]
    [InlineData(InvoiceStatus.Cancelled, "This invoice is cancelled, so it takes no payments.")]
    public async Task An_invoice_that_is_not_sent_or_overdue_takes_no_payment(InvoiceStatus status, string sentence)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            status,
            dueOn: Today.AddDays(5),
            payments: status == InvoiceStatus.Paid ? [Paid(100m)] : null);

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 1m));

        Assert.Equal(sentence, await DetailOf(response, HttpStatusCode.Conflict));
        Assert.Equal(status == InvoiceStatus.Paid ? 1 : 0, (await StoredPayments(Site.Lan, invoice.Id)).Count);
    }

    [DbFact]
    public async Task A_stale_version_is_a_409_and_records_nothing()
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent();

        using var response = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt.AddSeconds(-1), 1m));

        Assert.Equal("This invoice changed since you opened it; reload it.", await DetailOf(response, HttpStatusCode.Conflict));
        Assert.Empty(await StoredPayments(Site.Lan, invoice.Id));
    }

    [DbFact]
    public async Task Two_payments_of_the_whole_balance_from_one_version_let_one_win_and_the_balance_never_goes_below_zero()
    {
        for (var round = 0; round < 4; round++)
        {
            var (a, _) = await SignedIn();
            var (b, _) = await SignedIn();
            var invoice = await Sent(total: 100m);

            var results = await Task.WhenAll(
                Pay(a, "lan", invoice.Number, Payment(invoice.UpdatedAt, 100m)),
                Pay(b, "lan", invoice.Number, Payment(invoice.UpdatedAt, 100m)));
            foreach (var result in results)
            {
                result.Dispose();
            }

            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
            var stored = await StoredPayments(Site.Lan, invoice.Id);
            Assert.Equal(100m, stored.Sum(p => p.Amount));
            Assert.Equal(InvoiceStatus.Paid, (await StoredInvoice(Site.Lan, invoice.Id)).Status);
        }
    }

    [DbFact]
    public async Task Two_payments_from_two_fresh_versions_cannot_take_the_balance_below_zero()
    {
        var (session, _) = await SignedIn();
        var invoice = await Sent(total: 100m);
        using var first = await Pay(session, "lan", invoice.Number, Payment(invoice.UpdatedAt, 60m));
        var afterFirst = (await Ok(first, HttpStatusCode.Created)).GetProperty("updatedAt").GetDateTimeOffset();

        // The second admin opened the invoice after the first payment: a fresh version, and still 60 is too much.
        using var second = await Pay(session, "lan", invoice.Number, Payment(afterFirst, 60m));

        Assert.Equal(["The payment is more than the balance of $40.00."], await ErrorsOf(second, "amount"));
        Assert.Equal(60m, (await StoredPayments(Site.Lan, invoice.Id)).Sum(p => p.Amount));
    }

    [DbFact]
    public async Task Racing_payments_that_together_are_more_than_the_balance_never_overpay()
    {
        for (var round = 0; round < 3; round++)
        {
            var (a, _) = await SignedIn();
            var (b, _) = await SignedIn();
            var invoice = await Sent(total: 100m);

            // The first read of the version is the same for both: one wins, and the other is told to reload.
            var results = await Task.WhenAll(
                Pay(a, "lan", invoice.Number, Payment(invoice.UpdatedAt, 70m)),
                Pay(b, "lan", invoice.Number, Payment(invoice.UpdatedAt, 70m)));
            foreach (var result in results)
            {
                result.Dispose();
            }

            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
            Assert.Equal(70m, (await StoredPayments(Site.Lan, invoice.Id)).Sum(p => p.Amount));
        }
    }

    // ---- removing ----

    [DbFact]
    public async Task Removing_a_payment_from_an_open_invoice_raises_the_balance_and_keeps_the_status()
    {
        var (session, email) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            InvoiceStatus.Sent,
            100m,
            dueOn: Today.AddDays(5),
            payments: [(30m, Today.AddDays(-2), PaymentMethod.Cash, "R1", "keep out of audit"), Paid(20m)]);
        var detail = await GetInvoice(session, "lan", invoice.Number);
        var target = detail.GetProperty("payments")[0];

        using var response = await Unpay(
            session,
            "lan",
            invoice.Number,
            target.GetProperty("id").GetString()!,
            Version(detail.GetProperty("updatedAt").GetDateTimeOffset()));

        var body = await Ok(response);
        Assert.Equal("Sent", body.GetProperty("status").GetString());
        Assert.Equal(80m, Dec(body, "balance"));
        Assert.Equal(20m, Dec(body, "paid"));
        Assert.Single(body.GetProperty("payments").EnumerateArray());
        var row = Assert.Single(await AuditFor(invoice.Number));
        Assert.Equal("payment-remove", row.Action);
        Assert.Equal(email, row.Actor);
        var data = JsonNode.Parse(row.Data)!.AsObject();
        Assert.Equal(30m, data["amount"]!.GetValue<decimal>());
        Assert.Equal("Cash", data["method"]!.GetValue<string>());
        Assert.DoesNotContain("keep out of audit", row.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("R1", row.Data, StringComparison.Ordinal);
    }

    [DbTheory]
    [InlineData(5, "Sent")]
    [InlineData(0, "Sent")]
    [InlineData(-1, "Overdue")]
    public async Task Removing_a_payment_from_a_paid_invoice_reopens_it_by_the_due_date(int dueInDays, string expected)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            InvoiceStatus.Paid,
            100m,
            dueOn: Today.AddDays(dueInDays),
            payments: [Paid(60m), Paid(40m)]);
        var detail = await GetInvoice(session, "lan", invoice.Number);

        using var response = await Unpay(
            session,
            "lan",
            invoice.Number,
            detail.GetProperty("payments").EnumerateArray().Single(p => Dec(p, "amount") == 40m).GetProperty("id").GetString()!,
            Version(detail.GetProperty("updatedAt").GetDateTimeOffset()));

        var body = await Ok(response);
        Assert.Equal(expected, body.GetProperty("status").GetString());
        Assert.Equal(40m, Dec(body, "balance"));
        Assert.True(body.GetProperty("canRecordPayment").GetBoolean());
        Assert.Equal(dueInDays < 0, body.GetProperty("pastDue").GetBoolean());
    }

    [DbFact]
    public async Task An_unknown_payment_id_and_another_invoices_payment_are_404_and_remove_nothing()
    {
        var (session, _) = await SignedIn();
        var mine = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5), payments: [Paid(10m)]);
        var other = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5), payments: [Paid(10m)]);
        var otherPayment = Assert.Single(await StoredPayments(Site.Lan, other.Id));

        using var unknown = await Unpay(session, "lan", mine.Number, Guid.NewGuid().ToString(), Version(mine.UpdatedAt));
        using var foreign = await Unpay(session, "lan", mine.Number, otherPayment.Id.ToString(), Version(mine.UpdatedAt));
        using var notAGuid = await Unpay(session, "lan", mine.Number, "not-a-guid", Version(mine.UpdatedAt));
        using var empty = await Unpay(session, "lan", mine.Number, Guid.Empty.ToString(), Version(mine.UpdatedAt));

        foreach (var response in new[] { unknown, foreign, notAGuid, empty })
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        }

        Assert.Single(await StoredPayments(Site.Lan, mine.Id));
        Assert.Single(await StoredPayments(Site.Lan, other.Id));
    }

    [DbFact]
    public async Task Removing_with_a_stale_version_is_a_409_and_removes_nothing()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5), payments: [Paid(10m)]);
        var payment = Assert.Single(await StoredPayments(Site.Lan, invoice.Id));

        using var response = await Unpay(session, "lan", invoice.Number, payment.Id.ToString(), Version(invoice.UpdatedAt.AddSeconds(-1)));

        Assert.Equal("This invoice changed since you opened it; reload it.", await DetailOf(response, HttpStatusCode.Conflict));
        Assert.Single(await StoredPayments(Site.Lan, invoice.Id));
    }

    [DbFact]
    public async Task A_cancelled_invoices_payments_cannot_be_removed()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Cancelled, dueOn: Today.AddDays(5), payments: [Paid(10m)]);
        var payment = Assert.Single(await StoredPayments(Site.Lan, invoice.Id));

        using var response = await Unpay(session, "lan", invoice.Number, payment.Id.ToString(), Version(invoice.UpdatedAt));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Single(await StoredPayments(Site.Lan, invoice.Id));
    }

    [DbFact]
    public async Task Removing_needs_the_version_in_the_body()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5), payments: [Paid(10m)]);
        var payment = Assert.Single(await StoredPayments(Site.Lan, invoice.Id));

        using var response = await Unpay(session, "lan", invoice.Number, payment.Id.ToString(), new JsonObject());

        Assert.Equal(["expectedUpdatedAt"], await ErrorKeys(response));
        Assert.Single(await StoredPayments(Site.Lan, invoice.Id));
    }

    [DbFact]
    public async Task A_removal_racing_a_payment_from_one_version_lets_one_win()
    {
        var (a, _) = await SignedIn();
        var (b, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, 100m, dueOn: Today.AddDays(5), payments: [Paid(10m)]);
        var existing = Assert.Single(await StoredPayments(Site.Lan, invoice.Id));

        var results = await Task.WhenAll(
            Unpay(a, "lan", invoice.Number, existing.Id.ToString(), Version(invoice.UpdatedAt)),
            Pay(b, "lan", invoice.Number, Payment(invoice.UpdatedAt, 5m)));
        foreach (var result in results)
        {
            result.Dispose();
        }

        // Exactly one of the two landed: the removal leaves none, the payment leaves the old one and the new one.
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains((await StoredPayments(Site.Lan, invoice.Id)).Count, new[] { 0, 2 });
    }

    // ---- the amounts of the detail ----

    [DbFact]
    public async Task The_detail_shows_the_sum_of_its_own_payments_only()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            InvoiceStatus.Sent,
            90m,
            dueOn: Today.AddDays(5),
            payments: [Paid(10.10m), Paid(20.20m), Paid(30.30m)]);
        await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, 90m, dueOn: Today.AddDays(5), payments: [Paid(1m)]);

        var detail = await GetInvoice(session, "lan", invoice.Number);

        Assert.Equal(60.60m, Dec(detail, "paid"));
        Assert.Equal(29.40m, Dec(detail, "balance"));
    }

    [DbFact]
    public async Task A_paid_invoice_that_is_past_due_is_not_past_due_in_the_detail_either()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Paid, 10m, dueOn: Today.AddDays(-9), payments: [Paid(10m)]);

        var detail = await GetInvoice(session, "lan", invoice.Number);

        Assert.False(detail.GetProperty("pastDue").GetBoolean());
        Assert.Equal(JsonValueKind.Number, detail.GetProperty("balance").ValueKind);
        Assert.Equal(0m, Dec(detail, "balance"));
    }
}
