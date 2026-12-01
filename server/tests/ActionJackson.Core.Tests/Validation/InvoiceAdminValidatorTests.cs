using System.Text;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class InvoiceAdminValidatorTests
{
    private static readonly DateTimeOffset Moment = new(2026, 11, 20, 15, 30, 12, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static string Wire(string payload) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---- the list query ----

    private static ValidationErrors List(
        out InvoiceListQuery? query,
        string? site = null,
        string? status = null,
        string? q = null,
        string? limit = null,
        string? before = null) =>
        InvoiceListQueryValidator.Validate(site, status, q, limit, before, out query);

    [Fact]
    public void An_empty_query_lists_everything_with_the_default_limit()
    {
        var errors = List(out var query);

        Assert.True(errors.IsValid);
        Assert.Equal(new InvoiceListQuery(null, null, null, 50, null), query);
    }

    [Fact]
    public void Every_parameter_is_read()
    {
        var cursor = new InvoiceCursor(Moment, Site.Car, "INV-2026-0007");

        var errors = List(out var query, "car", "Overdue", "  jane ", "7", cursor.Encode());

        Assert.True(errors.IsValid);
        Assert.Equal(new InvoiceListQuery(Site.Car, InvoiceStatus.Overdue, "jane", 7, cursor), query);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("LAN")]
    [InlineData("lan,car")]
    public void An_unknown_site_is_refused(string site)
    {
        Assert.Equal(["site"], List(out _, site: site).Keys);
    }

    [Theory]
    [InlineData("paid")]
    [InlineData("PAID")]
    [InlineData("Unknown")]
    [InlineData("1")]
    [InlineData("Paid,Sent")]
    public void A_status_that_is_not_an_exact_name_is_refused(string status)
    {
        Assert.Equal(["status"], List(out _, status: status).Keys);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("1,2")]
    public void A_limit_outside_1_to_100_is_refused(string limit)
    {
        Assert.Equal(["limit"], List(out _, limit: limit).Keys);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("100")]
    public void The_limit_bounds_are_accepted(string limit)
    {
        Assert.True(List(out var query, limit: limit).IsValid);
        Assert.Equal(int.Parse(limit), query!.Limit);
    }

    [Fact]
    public void A_search_of_101_characters_is_refused_and_100_is_not()
    {
        Assert.True(List(out _, q: new string('a', 100)).IsValid);
        Assert.Equal(["q"], List(out _, q: new string('a', 101)).Keys);
    }

    [Theory]
    [InlineData("not a cursor")]
    [InlineData("AAAA")]
    public void A_forged_cursor_is_refused(string before)
    {
        Assert.Equal(["before"], List(out _, before: before).Keys);
    }

    [Fact]
    public void An_invoice_cursor_round_trips()
    {
        var cursor = new InvoiceCursor(Moment.AddTicks(7), Site.Lan, "INV-2026-12345");

        Assert.True(InvoiceCursor.TryDecode(cursor.Encode(), out var back));
        Assert.Equal(cursor, back);
    }

    [Theory]
    [InlineData("1.lan.INV-2026-001")]
    [InlineData("1.lan.INV-2026-1000000")]
    [InlineData("1.lan.INV-26-0001")]
    [InlineData("1.lan.inv-2026-0001")]
    [InlineData("1.lan.12345678")]
    [InlineData("1.main.INV-2026-0001")]
    [InlineData("1.lan.INV-2026-0001.extra")]
    public void A_well_encoded_but_wrong_invoice_cursor_is_refused(string payload)
    {
        Assert.False(InvoiceCursor.TryDecode(Wire(payload), out _));
    }

    [Fact]
    public void Each_kind_of_cursor_refuses_the_other_kinds_numbers()
    {
        var invoice = new InvoiceCursor(Moment, Site.Lan, "INV-2026-0001").Encode();
        var quote = new QuoteCursor(Moment, Site.Lan, "12345678").Encode();
        var consultation = new ConsultationCursor(Moment, Site.Lan, "12345678").Encode();

        Assert.False(QuoteCursor.TryDecode(invoice, out _));
        Assert.False(ConsultationCursor.TryDecode(invoice, out _));
        Assert.False(InvoiceCursor.TryDecode(quote, out _));
        Assert.False(InvoiceCursor.TryDecode(consultation, out _));
    }

    [Fact]
    public void The_quote_and_consultation_cursors_keep_their_exact_text()
    {
        // 2026-11-20 15:30:12 UTC as ticks, then the site and the number: the text a client may already hold.
        var ticks = Moment.UtcTicks;
        var expected = Wire($"{ticks}.car.12345678");

        Assert.Equal(expected, new QuoteCursor(Moment, Site.Car, "12345678").Encode());
        Assert.Equal(expected, new ConsultationCursor(Moment, Site.Car, "12345678").Encode());
        Assert.True(QuoteCursor.TryDecode(expected, out var quote));
        Assert.Equal(new QuoteCursor(Moment, Site.Car, "12345678"), quote);
        Assert.True(ConsultationCursor.TryDecode(expected, out var consultation));
        Assert.Equal(new ConsultationCursor(Moment, Site.Car, "12345678"), consultation);
    }

    // ---- the conversion ----

    [Fact]
    public void A_conversion_needs_the_quotes_status_and_version()
    {
        var errors = InvoiceConvertValidator.Validate(new InvoiceConvertInput("approved", null), out var convert);

        Assert.Null(convert);
        Assert.Equal(["expectedStatus", "expectedUpdatedAt"], errors.Keys.Order());
        Assert.Equal(["expectedStatus", "expectedUpdatedAt"], InvoiceConvertValidator.Validate(null, out _).Keys.Order());
    }

    [Fact]
    public void A_complete_conversion_is_read()
    {
        var errors = InvoiceConvertValidator.Validate(new InvoiceConvertInput("Approved", Moment), out var convert);

        Assert.True(errors.IsValid);
        Assert.Equal(new InvoiceConvert(QuoteStatus.Approved, Moment), convert);
    }

    // ---- the patch ----

    private static ValidationErrors Patch(
        out InvoicePatch? patch,
        string? status = "Sent",
        string? expected = "Draft",
        string? dueOn = null,
        string? notes = null,
        bool withVersion = true) =>
        InvoicePatchValidator.Validate(new InvoicePatchInput(status, expected, dueOn, notes, withVersion ? Moment : null), out patch);

    [Fact]
    public void A_move_with_a_due_date_and_notes_is_read()
    {
        var errors = Patch(out var patch, dueOn: "2026-12-15", notes: "  Net 14.  ");

        Assert.True(errors.IsValid);
        Assert.Equal(
            new InvoicePatch(InvoiceStatus.Draft, InvoiceStatus.Sent, new DateOnly(2026, 12, 15), true, "Net 14.", Moment),
            patch);
    }

    [Fact]
    public void A_save_of_the_due_date_alone_does_not_move_the_status()
    {
        var errors = Patch(out var patch, status: null, dueOn: "2026-12-15");

        Assert.True(errors.IsValid);
        Assert.Null(patch!.To);
        Assert.False(patch.SetNotes);
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("SENT")]
    [InlineData("Unknown")]
    [InlineData("")]
    [InlineData("1")]
    public void A_status_that_is_not_an_exact_name_is_a_400_on_status(string status)
    {
        Assert.Equal(["status"], Patch(out _, status: status).Keys);
    }

    [Fact]
    public void Paid_is_a_valid_name_so_the_workflow_not_the_validator_refuses_it()
    {
        Assert.True(Patch(out var patch, status: "Paid", expected: "Sent").IsValid);
        Assert.Equal(InvoiceStatus.Paid, patch!.To);
    }

    [Fact]
    public void The_expected_status_and_version_are_required()
    {
        Assert.Equal(["expectedStatus"], Patch(out _, expected: "draft").Keys);
        Assert.Equal(["expectedStatus"], Patch(out _, expected: null).Keys);
        Assert.Equal(["expectedUpdatedAt"], Patch(out _, withVersion: false).Keys);
    }

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("2026-1-5")]
    [InlineData("12/15/2026")]
    [InlineData("1999-12-31")]
    [InlineData("2100-01-01")]
    [InlineData("")]
    [InlineData("2026-12-15T00:00:00")]
    public void A_due_date_that_is_not_a_real_date_in_range_is_a_400_on_dueOn(string dueOn)
    {
        Assert.Equal(["dueOn"], Patch(out _, dueOn: dueOn).Keys);
    }

    [Fact]
    public void Notes_of_4000_are_kept_4001_are_refused_blank_clears_and_absent_keeps()
    {
        Assert.True(Patch(out var kept, status: null, notes: new string('n', 4000)).IsValid);
        Assert.Equal(4000, kept!.Notes!.Length);

        Assert.Equal(["notes"], Patch(out _, status: null, notes: new string('n', 4001)).Keys);

        Assert.True(Patch(out var cleared, status: null, notes: "   ").IsValid);
        Assert.True(cleared!.SetNotes);
        Assert.Null(cleared.Notes);

        Assert.True(Patch(out var kept2, notes: null).IsValid);
        Assert.False(kept2!.SetNotes);
    }

    [Fact]
    public void A_body_that_asks_for_nothing_is_refused()
    {
        Assert.Equal(["body"], Patch(out _, status: null).Keys);
        Assert.Equal(["expectedStatus", "expectedUpdatedAt", "body"], InvoicePatchValidator.Validate(new InvoicePatchInput(null, null, null, null, null), out _).Keys);
    }

    [Fact]
    public void No_body_at_all_is_refused()
    {
        Assert.False(InvoicePatchValidator.Validate(null, out var patch).IsValid);
        Assert.Null(patch);
    }

    // ---- a payment ----

    private static ValidationErrors Pay(
        out PaymentRequest? request,
        decimal? amount = 25.50m,
        string? paidOn = "2026-12-01",
        string? method = "Check",
        string? reference = null,
        string? note = null,
        bool withVersion = true) =>
        PaymentValidator.Validate(new PaymentInput(amount, paidOn, method, reference, note, withVersion ? Moment : null), Today, out request);

    [Fact]
    public void A_complete_payment_is_read_and_its_text_trimmed()
    {
        var errors = Pay(out var request, reference: "  CHK 1042 ", note: " Paid at the door. ");

        Assert.True(errors.IsValid);
        Assert.Equal(
            new PaymentRequest(25.50m, Today, PaymentMethod.Check, "CHK 1042", "Paid at the door.", Moment),
            request);
    }

    [Fact]
    public void A_blank_reference_and_note_are_null()
    {
        Assert.True(Pay(out var request, reference: "  ", note: "").IsValid);
        Assert.Null(request!.Reference);
        Assert.Null(request.Note);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("10.005")]
    [InlineData("10000000000")]
    [InlineData("9999999999.995")]
    public void An_amount_that_is_not_dollars_and_cents_over_zero_is_a_400_on_amount(string amount)
    {
        Assert.Equal(["amount"], Pay(out _, amount: decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)).Keys);
    }

    [Theory]
    [InlineData("0.01")]
    [InlineData("25.5")]
    [InlineData("9999999999.99")]
    public void The_smallest_amount_and_money_max_are_accepted(string amount)
    {
        Assert.True(Pay(out var request, amount: decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)).IsValid);
        Assert.Equal(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), request!.Amount);
    }

    [Fact]
    public void Money_max_is_the_top_of_the_accepted_range()
    {
        Assert.True(Pay(out _, amount: Money.Max).IsValid);
        Assert.Equal(["amount"], Pay(out _, amount: Money.Max + 0.01m).Keys);
    }

    [Fact]
    public void A_missing_amount_is_refused()
    {
        Assert.Equal(["amount"], Pay(out _, amount: null).Keys);
    }

    [Theory]
    [InlineData("2026-12-02")]
    [InlineData("2099-12-31")]
    [InlineData("1999-12-31")]
    [InlineData("2026-02-30")]
    [InlineData("12/01/2026")]
    [InlineData("")]
    [InlineData(null)]
    public void A_date_after_today_or_before_2000_or_not_real_is_a_400_on_paidOn(string? paidOn)
    {
        Assert.Equal(["paidOn"], Pay(out _, paidOn: paidOn).Keys);
    }

    [Theory]
    [InlineData("2026-12-01")]
    [InlineData("2000-01-01")]
    public void Today_and_the_first_day_of_2000_are_accepted(string paidOn)
    {
        Assert.True(Pay(out _, paidOn: paidOn).IsValid);
    }

    [Fact]
    public void Chicago_today_is_accepted_even_when_it_is_already_tomorrow_in_UTC()
    {
        // 23:30 on 1 December in Chicago is 05:30 on 2 December in UTC: the date the API passes in is Chicago's.
        var instant = new DateTimeOffset(2026, 12, 2, 5, 30, 0, TimeSpan.Zero);
        var today = BusinessTime.LocalDate(instant);

        Assert.Equal(new DateOnly(2026, 12, 1), today);
        Assert.True(PaymentValidator.Validate(new PaymentInput(1m, "2026-12-01", "Cash", null, null, Moment), today, out _).IsValid);
        Assert.Equal(
            ["paidOn"],
            PaymentValidator.Validate(new PaymentInput(1m, "2026-12-02", "Cash", null, null, Moment), today, out _).Keys);
    }

    [Theory]
    [InlineData("cash")]
    [InlineData("CASH")]
    [InlineData("Bank transfer")]
    [InlineData("Wire")]
    [InlineData("")]
    [InlineData(null)]
    public void A_method_that_is_not_an_exact_name_is_a_400_on_method(string? method)
    {
        Assert.Equal(["method"], Pay(out _, method: method).Keys);
    }

    [Fact]
    public void A_reference_of_100_and_a_note_of_500_are_kept_and_one_more_is_refused()
    {
        Assert.True(Pay(out _, reference: new string('r', 100), note: new string('n', 500)).IsValid);
        Assert.Equal(["reference"], Pay(out _, reference: new string('r', 101)).Keys);
        Assert.Equal(["note"], Pay(out _, note: new string('n', 501)).Keys);
    }

    [Fact]
    public void A_reference_is_one_line()
    {
        Assert.Equal(["reference"], Pay(out _, reference: "line one\nline two").Keys);
        Assert.True(Pay(out _, note: "line one\nline two").IsValid);
    }

    [Fact]
    public void A_payment_needs_the_invoices_version()
    {
        Assert.Equal(["expectedUpdatedAt"], Pay(out _, withVersion: false).Keys);
        Assert.False(PaymentValidator.Validate(null, Today, out var request).IsValid);
        Assert.Null(request);
    }

    // ---- removing a payment ----

    [Fact]
    public void Removing_a_payment_needs_the_invoices_version()
    {
        Assert.Equal(["expectedUpdatedAt"], PaymentRemoveValidator.Validate(new PaymentRemoveInput(null), out _).Keys);
        Assert.Equal(["expectedUpdatedAt"], PaymentRemoveValidator.Validate(null, out _).Keys);

        Assert.True(PaymentRemoveValidator.Validate(new PaymentRemoveInput(Moment), out var at).IsValid);
        Assert.Equal(Moment, at);
    }
}
