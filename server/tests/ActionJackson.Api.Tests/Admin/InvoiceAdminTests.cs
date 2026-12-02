using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// The admin's invoice reads (the list and the detail) and the changes of an invoice that are not payments: its status,
// its due date and its notes.
[Collection(InvoiceCollection.Name)]
public class InvoiceAdminTests(SharedAdminHost shared) : InvoiceTestBase(shared)
{
    private const string List = "/api/admin/invoices";

    private static string[] Numbers(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("invoiceNumber").GetString()!)];

    private static string[] Sites(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("site").GetString()!)];

    private async Task<JsonElement> ListOf(AdminSession session, string query)
    {
        using var response = await session.Get($"{List}?{query}");
        return await Ok(response);
    }

    // ---- the list ----

    [DbFact]
    public async Task The_list_merges_both_sites_newest_first_and_tags_each_row()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var oldest = await SeedInvoice(Site.Lan, $"{token} oldest", InvoiceStatus.Sent, 100m, dueOn: Today.AddDays(5), at: Base.AddHours(1));
        var middle = await SeedInvoice(Site.Car, $"{token} middle", InvoiceStatus.Draft, 40m, at: Base.AddHours(2));
        var newest = await SeedInvoice(
            Site.Lan,
            $"{token} newest",
            InvoiceStatus.Overdue,
            250m,
            issuedOn: Today.AddDays(-40),
            dueOn: Today.AddDays(-10),
            at: Base.AddHours(3),
            payments: [Paid(100m)]);

        var list = await ListOf(session, $"q={token}");

        Assert.Equal([newest.Number, middle.Number, oldest.Number], Numbers(list));
        Assert.Equal(["lan", "car", "lan"], Sites(list));
        Assert.Equal(JsonValueKind.Null, list.GetProperty("next").ValueKind);
        var first = list.GetProperty("items")[0];
        Assert.Equal($"{token} newest", first.GetProperty("customerName").GetString());
        Assert.Equal(newest.QuoteNumber, first.GetProperty("quoteNumber").GetString());
        Assert.Equal("Overdue", first.GetProperty("status").GetString());
        Assert.Equal(250m, Dec(first, "total"));
        Assert.Equal(100m, Dec(first, "paid"));
        Assert.Equal(150m, Dec(first, "balance"));
        Assert.Equal(Date(Today.AddDays(-40)), first.GetProperty("issuedOn").GetString());
        Assert.Equal(Date(Today.AddDays(-10)), first.GetProperty("dueOn").GetString());
        Assert.True(first.GetProperty("pastDue").GetBoolean());
        Assert.Equal(Base.AddHours(3), first.GetProperty("createdAt").GetDateTimeOffset());
        Assert.False(first.TryGetProperty("lines", out _), "the list never carries the lines");
        var draft = list.GetProperty("items")[1];
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("dueOn").ValueKind);
        Assert.False(draft.GetProperty("pastDue").GetBoolean());
        Assert.False(list.GetProperty("items")[2].GetProperty("pastDue").GetBoolean(), "due in the future");
    }

    [DbFact]
    public async Task Past_due_needs_a_balance_and_a_sent_or_overdue_status_and_a_due_date_before_Chicagos_today()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var late = Today.AddDays(-1);
        var sentLate = await SeedInvoice(Site.Lan, $"{token} a", InvoiceStatus.Sent, 100m, dueOn: late);
        var dueToday = await SeedInvoice(Site.Lan, $"{token} b", InvoiceStatus.Sent, 100m, dueOn: Today);
        var paid = await SeedInvoice(Site.Lan, $"{token} c", InvoiceStatus.Paid, 100m, dueOn: late, payments: [Paid(100m)]);
        var cancelled = await SeedInvoice(Site.Lan, $"{token} d", InvoiceStatus.Cancelled, 100m, dueOn: late);
        var draft = await SeedInvoice(Site.Lan, $"{token} e", InvoiceStatus.Draft, 100m, dueOn: late);

        var list = await ListOf(session, $"q={token}");

        var byNumber = list.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("invoiceNumber").GetString()!, item => item.GetProperty("pastDue").GetBoolean());
        Assert.True(byNumber[sentLate.Number]);
        Assert.False(byNumber[dueToday.Number]);
        Assert.False(byNumber[paid.Number]);
        Assert.False(byNumber[cancelled.Number]);
        Assert.False(byNumber[draft.Number]);
    }

    [DbFact]
    public async Task The_site_and_status_filters_keep_only_what_they_name()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var lan = await SeedInvoice(Site.Lan, $"{token} a", InvoiceStatus.Sent);
        var car = await SeedInvoice(Site.Car, $"{token} b", InvoiceStatus.Overdue);
        await SeedInvoice(Site.Lan, $"{token} c", InvoiceStatus.Paid);

        Assert.Equal([lan.Number], Numbers(await ListOf(session, $"q={token}&site=lan&status=Sent")));
        Assert.Equal([car.Number], Numbers(await ListOf(session, $"q={token}&site=car")));
        Assert.Equal([car.Number], Numbers(await ListOf(session, $"q={token}&status=Overdue")));
    }

    [DbFact]
    public async Task The_search_matches_name_email_invoice_number_and_quote_number_in_any_case()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var byName = await SeedInvoice(Site.Lan, $"{token} Jane Doe");
        var byEmail = await SeedInvoice(Site.Car, "Someone Else", email: $"{token}.mail@Example.com");
        var byNumber = await SeedInvoice(Site.Lan, "Third Person");

        Assert.Equal([byName.Number], Numbers(await ListOf(session, $"q={token.ToUpperInvariant()}+jane")));
        Assert.Equal([byEmail.Number], Numbers(await ListOf(session, $"q={token.ToUpperInvariant()}.MAIL")));
        Assert.Contains(byNumber.Number, Numbers(await ListOf(session, $"q={byNumber.Number.ToLowerInvariant()}")));
        Assert.Contains(byNumber.Number, Numbers(await ListOf(session, $"q={byNumber.QuoteNumber}")));
    }

    [DbFact]
    public async Task Wildcards_in_the_search_match_only_themselves()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var percent = await SeedInvoice(Site.Lan, $"{token} 100% sure");
        await SeedInvoice(Site.Lan, $"{token} 100 sure");
        var underscore = await SeedInvoice(Site.Car, $"{token} a_b");
        await SeedInvoice(Site.Car, $"{token} axb");
        var backslash = await SeedInvoice(Site.Lan, $@"{token} c\d");
        await SeedInvoice(Site.Lan, $"{token} cd");

        Assert.Equal([percent.Number], Numbers(await ListOf(session, $"q={token}+100%25")));
        Assert.Equal([underscore.Number], Numbers(await ListOf(session, $"q={token}+a_b")));
        Assert.Equal([backslash.Number], Numbers(await ListOf(session, $"q={token}+c%5Cd")));
    }

    [DbFact]
    public async Task Paging_follows_the_cursor_through_rows_with_the_same_instant_without_a_repeat_or_a_gap()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var same = Base.AddDays(3);
        var expected = new List<string>();
        for (var i = 0; i < 7; i++)
        {
            // One instant for all of them, on both sites: the order is then the site's name and the number high to low.
            expected.Add((await SeedInvoice(i % 2 == 0 ? Site.Lan : Site.Car, $"{token} {i}", at: same)).Number);
        }

        var seen = new List<string>();
        string? before = null;
        var pages = 0;
        do
        {
            var list = await ListOf(session, $"q={token}&limit=3" + (before is null ? "" : $"&before={before}"));
            seen.AddRange(Numbers(list));
            before = list.GetProperty("next").ValueKind == JsonValueKind.Null ? null : list.GetProperty("next").GetString();
            pages++;
        }
        while (before is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(expected.Count, seen.Count);
        Assert.Equal(expected.Order(), seen.Order());
        Assert.Equal(seen.Count, seen.Distinct().Count());
    }

    [DbFact]
    public async Task Numbers_of_different_widths_page_in_one_bytewise_order()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var same = Base.AddDays(4);
        var numbers = new[] { "INV-2026-9999", "INV-2026-10000", "INV-2026-0100", "INV-2026-100000" };
        foreach (var number in numbers)
        {
            await SeedInvoice(Site.Lan, $"{token} {number}", number: number, at: same);
        }

        var seen = new List<string>();
        string? before = null;
        var pages = 0;
        do
        {
            var list = await ListOf(session, $"q={token}&limit=1" + (before is null ? "" : $"&before={before}"));
            seen.AddRange(Numbers(list));
            before = list.GetProperty("next").ValueKind == JsonValueKind.Null ? null : list.GetProperty("next").GetString();
            pages++;
        }
        while (before is not null && pages < 10);

        Assert.Equal(numbers.Order(StringComparer.Ordinal).Reverse(), seen);
    }

    [DbFact]
    public async Task The_limit_bounds_are_1_to_100()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        await SeedInvoice(Site.Lan, $"{token} a");
        await SeedInvoice(Site.Lan, $"{token} b");

        Assert.Single((await ListOf(session, $"q={token}&limit=1")).GetProperty("items").EnumerateArray());
        Assert.Equal(2, (await ListOf(session, $"q={token}&limit=100")).GetProperty("items").GetArrayLength());
        foreach (var bad in new[] { "0", "101", "-1", "x", "1.5" })
        {
            using var response = await session.Get($"{List}?limit={bad}");
            Assert.Equal(["limit"], await ErrorKeys(response));
        }
    }

    [DbTheory]
    [InlineData("site=main")]
    [InlineData("site=lan,car")]
    [InlineData("status=paid")]
    [InlineData("status=Unknown")]
    [InlineData("before=forged")]
    [InlineData("before=MS5sYW4uMTIzNDU2Nzg")]
    public async Task A_bad_parameter_is_a_400_keyed_by_its_name(string query)
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get($"{List}?{query}");

        Assert.Equal([query.Split('=')[0]], await ErrorKeys(response));
    }

    [DbFact]
    public async Task A_quote_or_consultation_cursor_is_refused_by_the_invoice_list_and_the_other_way_round()
    {
        var (session, _) = await SignedIn();
        var quoteCursor = new QuoteCursor(Base, Site.Lan, "12345678").Encode();
        var invoiceCursor = new InvoiceCursor(Base, Site.Lan, "INV-2026-0001").Encode();

        using var one = await session.Get($"{List}?before={quoteCursor}");
        using var two = await session.Get($"/api/admin/quotes?before={invoiceCursor}");
        using var three = await session.Get($"/api/admin/consultations?before={invoiceCursor}");

        Assert.Equal(["before"], await ErrorKeys(one));
        Assert.Equal(["before"], await ErrorKeys(two));
        Assert.Equal(["before"], await ErrorKeys(three));
    }

    [DbFact]
    public async Task The_balances_of_the_list_match_the_detail()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var invoice = await SeedInvoice(
            Site.Lan,
            token,
            InvoiceStatus.Sent,
            333.33m,
            dueOn: Today.AddDays(3),
            payments: [Paid(100.10m), Paid(0.01m), Paid(99.99m)]);

        var item = (await ListOf(session, $"q={token}")).GetProperty("items")[0];
        var detail = await GetInvoice(session, "lan", invoice.Number);

        Assert.Equal(200.10m, Dec(item, "paid"));
        Assert.Equal(133.23m, Dec(item, "balance"));
        Assert.Equal(Dec(item, "paid"), Dec(detail, "paid"));
        Assert.Equal(Dec(item, "balance"), Dec(detail, "balance"));
        Assert.Equal(Dec(item, "total"), Dec(detail, "total"));
    }

    // ---- the detail ----

    [DbFact]
    public async Task The_detail_has_the_amounts_the_payments_oldest_first_and_what_may_be_done()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            InvoiceStatus.Sent,
            120m,
            issuedOn: Today.AddDays(-5),
            dueOn: Today.AddDays(9),
            notes: "Net 14.",
            payments:
            [
                (30m, Today.AddDays(-1), PaymentMethod.Card, "AUTH 9", "second"),
                (20m, Today.AddDays(-3), PaymentMethod.BankTransfer, null, null),
            ]);

        var detail = await GetInvoice(session, "lan", invoice.Number);

        Assert.Equal("lan", detail.GetProperty("site").GetString());
        Assert.Equal(invoice.Number, detail.GetProperty("invoiceNumber").GetString());
        Assert.Equal(invoice.QuoteNumber, detail.GetProperty("quoteNumber").GetString());
        Assert.Equal("Sent", detail.GetProperty("status").GetString());
        Assert.Equal(120m, Dec(detail, "total"));
        Assert.Equal(50m, Dec(detail, "paid"));
        Assert.Equal(70m, Dec(detail, "balance"));
        Assert.Equal(Date(Today.AddDays(-5)), detail.GetProperty("issuedOn").GetString());
        Assert.Equal(Date(Today.AddDays(9)), detail.GetProperty("dueOn").GetString());
        Assert.Equal("Net 14.", detail.GetProperty("notes").GetString());
        Assert.True(detail.GetProperty("canRecordPayment").GetBoolean());
        Assert.False(detail.GetProperty("pastDue").GetBoolean());
        Assert.Empty(detail.GetProperty("allowedStatuses").EnumerateArray());
        var payments = detail.GetProperty("payments").EnumerateArray().ToList();
        Assert.Equal([20m, 30m], payments.Select(p => Dec(p, "amount")));
        Assert.Equal(["BankTransfer", "Card"], payments.Select(p => p.GetProperty("method").GetString()));
        Assert.Equal(JsonValueKind.Null, payments[0].GetProperty("reference").ValueKind);
        Assert.Equal("AUTH 9", payments[1].GetProperty("reference").GetString());
        Assert.Equal("second", payments[1].GetProperty("note").GetString());
        Assert.Equal(Date(Today.AddDays(-3)), payments[0].GetProperty("paidOn").GetString());
        Assert.True(Guid.TryParse(payments[0].GetProperty("id").GetString(), out _));
    }

    [DbFact]
    public async Task A_customer_with_no_phone_shows_the_one_given_with_the_quote()
    {
        var (session, _) = await SignedIn();
        var withFallback = await SeedInvoice(
            Site.Lan,
            Token(),
            customerPhone: null,
            quoteDetails: """{"customer":{"phone":"(555) 000-1111"}}""");
        var neither = await SeedInvoice(Site.Lan, Token(), customerPhone: " ");

        var one = await GetInvoice(session, "lan", withFallback.Number);
        var two = await GetInvoice(session, "lan", neither.Number);

        Assert.Equal("(555) 000-1111", one.GetProperty("customer").GetProperty("phone").GetString());
        Assert.Equal(JsonValueKind.Null, two.GetProperty("customer").GetProperty("phone").ValueKind);
        Assert.Equal(withFallback.Email, one.GetProperty("customer").GetProperty("email").GetString());
    }

    [DbTheory]
    [InlineData(InvoiceStatus.Draft, "Sent,Cancelled", false, true)]
    [InlineData(InvoiceStatus.Paid, "", false, false)]
    [InlineData(InvoiceStatus.Cancelled, "", false, false)]
    public async Task The_allowed_statuses_and_the_payment_and_due_date_flags_follow_the_workflow(
        InvoiceStatus status,
        string allowed,
        bool canPay,
        bool canEditDue)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            status,
            dueOn: Today.AddDays(5),
            payments: status == InvoiceStatus.Paid ? [Paid(100m)] : null);

        var detail = await GetInvoice(session, "lan", invoice.Number);

        Assert.Equal(
            allowed.Length == 0 ? [] : allowed.Split(','),
            detail.GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(canPay, detail.GetProperty("canRecordPayment").GetBoolean());
        Assert.Equal(canEditDue, detail.GetProperty("canEditDueDate").GetBoolean());
    }

    [DbFact]
    public async Task A_sent_invoice_past_its_due_date_may_go_overdue_and_one_not_yet_due_may_not()
    {
        var (session, _) = await SignedIn();
        var late = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(-2));
        var early = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today);
        var overdueMoved = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Overdue, dueOn: Today.AddDays(2));
        var overdueStill = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Overdue, dueOn: Today.AddDays(-2));

        Assert.Equal(["Overdue", "Cancelled"], (await GetInvoice(session, "lan", late.Number)).GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(["Cancelled"], (await GetInvoice(session, "lan", early.Number)).GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(["Sent", "Cancelled"], (await GetInvoice(session, "lan", overdueMoved.Number)).GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(["Cancelled"], (await GetInvoice(session, "lan", overdueStill.Number)).GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));
    }

    [DbTheory]
    [InlineData("lan", "INV-2026-1")]
    [InlineData("lan", "INV-2026-001")]
    [InlineData("lan", "INV-2026-1000000")]
    [InlineData("lan", "inv-2026-0001")]
    [InlineData("lan", "INV-26-0001")]
    [InlineData("lan", "12345678")]
    [InlineData("main", "INV-2026-0001")]
    [InlineData("LAN", "INV-2026-0001")]
    [InlineData("lan", "INV-2026-0001%0A")]
    public async Task A_route_that_is_not_an_invoice_of_a_business_site_is_a_404_everywhere(string site, string number)
    {
        var (session, _) = await SignedIn();

        using var get = await session.Get(InvoicePath(site, number));
        using var patch = await PatchInvoice(session, site, number, Edit("Draft", Base, notes: "x"));
        using var pay = await Pay(session, site, number, Payment(Base, 1m));
        using var unpay = await Unpay(session, site, number, Guid.NewGuid().ToString(), Version(Base));

        foreach (var response in new[] { get, patch, pay, unpay })
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        }
    }

    [DbFact]
    public async Task A_lan_invoice_is_unknown_on_the_car_route_and_never_read_from_the_car_schema()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(3));

        using var get = await session.Get(InvoicePath("car", invoice.Number));
        using var patch = await PatchInvoice(session, "car", invoice.Number, Edit("Sent", invoice.UpdatedAt, notes: "x"));
        using var pay = await Pay(session, "car", invoice.Number, Payment(invoice.UpdatedAt, 5m));

        await FormsHost.AssertProblem(get, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(patch, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(pay, HttpStatusCode.NotFound);
        Assert.Empty(await StoredPayments(Site.Lan, invoice.Id));
        Assert.Null((await StoredInvoice(Site.Lan, invoice.Id)).Notes);
    }

    [DbFact]
    public async Task An_unknown_invoice_number_is_a_404()
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get(InvoicePath("lan", "INV-2026-999999"));

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }

    // ---- a change of status ----

    [DbFact]
    public async Task Sending_a_draft_with_a_due_date_issues_it_today()
    {
        var (session, email) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft);

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, "Sent", Date(Today.AddDays(14))));

        var body = await Ok(response);
        Assert.Equal("Sent", body.GetProperty("status").GetString());
        Assert.Equal(Date(Today), body.GetProperty("issuedOn").GetString());
        Assert.Equal(Date(Today.AddDays(14)), body.GetProperty("dueOn").GetString());
        Assert.True(body.GetProperty("canRecordPayment").GetBoolean());
        Assert.True(body.GetProperty("updatedAt").GetDateTimeOffset() > invoice.UpdatedAt);
        var row = Assert.Single(await AuditFor(invoice.Number));
        Assert.Equal("invoice-update", row.Action);
        Assert.Equal(email, row.Actor);
        var data = JsonNode.Parse(row.Data)!.AsObject();
        Assert.Equal("Draft", data["from"]!.GetValue<string>());
        Assert.Equal("Sent", data["to"]!.GetValue<string>());
        Assert.Null(data["fromDueOn"]);
        Assert.Equal(Date(Today.AddDays(14)), data["toDueOn"]!.GetValue<string>());
        Assert.False(data["notesChanged"]!.GetValue<bool>());
    }

    [DbFact]
    public async Task Sending_a_draft_without_a_due_date_anywhere_is_a_400_on_dueOn_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft);

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, "Sent"));

        Assert.Equal(["Choose a due date."], await ErrorsOf(response, "dueOn"));
        var stored = await StoredInvoice(Site.Lan, invoice.Id);
        Assert.Equal(InvoiceStatus.Draft, stored.Status);
        Assert.Equal(invoice.UpdatedAt, stored.UpdatedAt);
        Assert.Null(stored.IssuedOn);
    }

    [DbFact]
    public async Task A_draft_with_a_stored_due_date_is_sent_without_one_in_the_request()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft, dueOn: Today.AddDays(30));

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, "Sent"));

        var body = await Ok(response);
        Assert.Equal(Date(Today.AddDays(30)), body.GetProperty("dueOn").GetString());
        Assert.Equal(Date(Today), body.GetProperty("issuedOn").GetString());
    }

    [DbTheory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(366, false)]
    public async Task A_stored_due_date_is_checked_against_the_issue_date_when_the_draft_is_sent(int days, bool allowed)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft, dueOn: Today.AddDays(days));

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, "Sent"));

        if (allowed)
        {
            Assert.Equal("Sent", (await Ok(response)).GetProperty("status").GetString());
        }
        else
        {
            Assert.Single(await ErrorsOf(response, "dueOn"));
            var stored = await StoredInvoice(Site.Lan, invoice.Id);
            Assert.Equal(InvoiceStatus.Draft, stored.Status);
            Assert.Null(stored.IssuedOn);
        }
    }

    [DbFact]
    public async Task A_draft_may_be_cancelled_and_cancelled_is_final()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft);

        using var cancel = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, "Cancelled"));
        var cancelled = await Ok(cancel);
        var version = cancelled.GetProperty("updatedAt").GetDateTimeOffset();

        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Empty(cancelled.GetProperty("allowedStatuses").EnumerateArray());
        foreach (var target in new[] { "Draft", "Sent", "Overdue", "Paid" })
        {
            using var refused = await PatchInvoice(session, "lan", invoice.Number, Edit("Cancelled", version, target, Date(Today.AddDays(5))));
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }
    }

    [DbFact]
    public async Task Paid_cannot_be_chosen_by_hand_from_any_status()
    {
        var (session, _) = await SignedIn();
        var draft = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft, dueOn: Today.AddDays(5));
        var sent = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5));
        var overdue = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Overdue, dueOn: Today.AddDays(-5));

        foreach (var (invoice, status) in new[] { (draft, "Draft"), (sent, "Sent"), (overdue, "Overdue") })
        {
            using var response = await PatchInvoice(session, "lan", invoice.Number, Edit(status, invoice.UpdatedAt, "Paid"));
            Assert.Equal(InvoiceWorkflow.PaidByHandSentence, await DetailOf(response, HttpStatusCode.Conflict));
            Assert.Equal(Enum.Parse<InvoiceStatus>(status), (await StoredInvoice(Site.Lan, invoice.Id)).Status);
        }
    }

    [DbTheory]
    [InlineData("sent")]
    [InlineData("SENT")]
    [InlineData("Unknown")]
    [InlineData("")]
    [InlineData("1")]
    public async Task A_status_that_is_not_an_exact_name_is_a_400_on_status(string status)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft);

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, status, Date(Today.AddDays(3))));

        Assert.Equal(["status"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task Sent_goes_overdue_only_after_the_due_date_and_overdue_goes_back_only_from_today_on()
    {
        var (session, _) = await SignedIn();
        var notYet = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today);
        var late = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(-1));
        var stillLate = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Overdue, dueOn: Today.AddDays(-1));
        var moved = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Overdue, dueOn: Today.AddDays(-1));

        using var tooSoon = await PatchInvoice(session, "lan", notYet.Number, Edit("Sent", notYet.UpdatedAt, "Overdue"));
        using var ok = await PatchInvoice(session, "lan", late.Number, Edit("Sent", late.UpdatedAt, "Overdue"));
        using var backLate = await PatchInvoice(session, "lan", stillLate.Number, Edit("Overdue", stillLate.UpdatedAt, "Sent"));
        using var backWithNewDate = await PatchInvoice(session, "lan", moved.Number, Edit("Overdue", moved.UpdatedAt, "Sent", Date(Today.AddDays(7))));

        Assert.Equal(HttpStatusCode.Conflict, tooSoon.StatusCode);
        Assert.Equal("Overdue", (await Ok(ok)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, backLate.StatusCode);
        var back = await Ok(backWithNewDate);
        Assert.Equal("Sent", back.GetProperty("status").GetString());
        Assert.Equal(Date(Today.AddDays(7)), back.GetProperty("dueOn").GetString());
    }

    [DbTheory]
    [InlineData(InvoiceStatus.Sent)]
    [InlineData(InvoiceStatus.Overdue)]
    public async Task An_invoice_with_payments_cannot_be_cancelled_and_one_without_can(InvoiceStatus status)
    {
        var (session, _) = await SignedIn();
        var due = status == InvoiceStatus.Overdue ? Today.AddDays(-3) : Today.AddDays(3);
        var paid = await SeedInvoice(Site.Lan, Token(), status, dueOn: due, payments: [Paid(10m)]);
        var unpaid = await SeedInvoice(Site.Lan, Token(), status, dueOn: due);

        using var refused = await PatchInvoice(session, "lan", paid.Number, Edit(status.ToString(), paid.UpdatedAt, "Cancelled"));
        using var allowed = await PatchInvoice(session, "lan", unpaid.Number, Edit(status.ToString(), unpaid.UpdatedAt, "Cancelled"));

        Assert.Equal("This invoice has payments. Remove them first.", await DetailOf(refused, HttpStatusCode.Conflict));
        Assert.Equal(status, (await StoredInvoice(Site.Lan, paid.Id)).Status);
        Assert.Equal("Cancelled", (await Ok(allowed)).GetProperty("status").GetString());
    }

    [DbFact]
    public async Task A_stale_version_or_status_is_a_409_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5));

        using var oldVersion = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt.AddSeconds(-1), notes: "x"));
        using var oldStatus = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, notes: "x"));

        Assert.Equal("This invoice changed since you opened it; reload it.", await DetailOf(oldVersion, HttpStatusCode.Conflict));
        Assert.Equal("This invoice changed since you opened it; reload it.", await DetailOf(oldStatus, HttpStatusCode.Conflict));
        var stored = await StoredInvoice(Site.Lan, invoice.Id);
        Assert.Null(stored.Notes);
        Assert.Equal(invoice.UpdatedAt, stored.UpdatedAt);
    }

    [DbFact]
    public async Task Two_saves_from_one_version_let_one_win_and_the_other_reload()
    {
        var (a, _) = await SignedIn();
        var (b, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5));

        var results = await Task.WhenAll(
            PatchInvoice(a, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt, notes: "from a")),
            PatchInvoice(b, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt, notes: "from b")));
        foreach (var result in results)
        {
            result.Dispose();
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        Assert.Contains((await StoredInvoice(Site.Lan, invoice.Id)).Notes, new[] { "from a", "from b" });
    }

    [DbFact]
    public async Task A_body_that_changes_nothing_is_a_409_and_one_that_asks_for_nothing_is_a_400()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5), notes: "same");

        using var same = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt, "Sent", Date(Today.AddDays(5)), "same"));
        using var empty = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt));

        Assert.Equal(HttpStatusCode.Conflict, same.StatusCode);
        Assert.Equal(["body"], await ErrorKeys(empty));
        Assert.Equal(invoice.UpdatedAt, (await StoredInvoice(Site.Lan, invoice.Id)).UpdatedAt);
    }

    // ---- the due date ----

    [DbTheory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(365, true)]
    [InlineData(366, false)]
    public async Task A_drafts_due_date_is_from_today_to_365_days_after(int days, bool allowed)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft);

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, dueOn: Date(Today.AddDays(days))));

        if (allowed)
        {
            Assert.Equal(Date(Today.AddDays(days)), (await Ok(response)).GetProperty("dueOn").GetString());
        }
        else
        {
            Assert.Single(await ErrorsOf(response, "dueOn"));
            Assert.Null((await StoredInvoice(Site.Lan, invoice.Id)).DueOn);
        }
    }

    [DbTheory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(365, true)]
    [InlineData(366, false)]
    public async Task An_issued_invoices_due_date_is_from_its_issue_date_to_365_days_after(int days, bool allowed)
    {
        var (session, _) = await SignedIn();
        var issued = Today.AddDays(-20);
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, issuedOn: issued, dueOn: Today.AddDays(5));

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt, dueOn: Date(issued.AddDays(days))));

        if (allowed)
        {
            Assert.Equal(Date(issued.AddDays(days)), (await Ok(response)).GetProperty("dueOn").GetString());
        }
        else
        {
            Assert.Single(await ErrorsOf(response, "dueOn"));
            Assert.Equal(Today.AddDays(5), (await StoredInvoice(Site.Lan, invoice.Id)).DueOn);
        }
    }

    [DbTheory]
    [InlineData(InvoiceStatus.Paid)]
    [InlineData(InvoiceStatus.Cancelled)]
    public async Task The_due_date_of_a_paid_or_cancelled_invoice_cannot_change(InvoiceStatus status)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(
            Site.Lan,
            Token(),
            status,
            dueOn: Today.AddDays(5),
            payments: status == InvoiceStatus.Paid ? [Paid(100m)] : null);

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit(status.ToString(), invoice.UpdatedAt, dueOn: Date(Today.AddDays(6))));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Today.AddDays(5), (await StoredInvoice(Site.Lan, invoice.Id)).DueOn);
    }

    [DbTheory]
    [InlineData("2026-02-30")]
    [InlineData("2100-01-01")]
    [InlineData("1999-12-31")]
    [InlineData("12/15/2026")]
    [InlineData("0001-01-01")]
    [InlineData("9999-12-31")]
    [InlineData("")]
    public async Task A_due_date_that_is_not_a_real_date_in_range_is_a_400_and_never_does_arithmetic(string dueOn)
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Draft);

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Draft", invoice.UpdatedAt, dueOn: dueOn));

        Assert.Equal(["dueOn"], await ErrorKeys(response));
    }

    // ---- the notes ----

    [DbFact]
    public async Task Notes_of_4000_are_kept_4001_are_refused_blank_clears_and_absent_keeps()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5), notes: "first");

        using var tooLong = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt, notes: new string('n', 4001)));
        Assert.Equal(["notes"], await ErrorKeys(tooLong));
        Assert.Equal("first", (await StoredInvoice(Site.Lan, invoice.Id)).Notes);

        using var longest = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt, notes: new string('n', 4000)));
        var written = await Ok(longest);
        Assert.Equal(4000, written.GetProperty("notes").GetString()!.Length);
        var version = written.GetProperty("updatedAt").GetDateTimeOffset();

        using var untouched = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", version, dueOn: Date(Today.AddDays(6))));
        var kept = await Ok(untouched);
        Assert.Equal(4000, kept.GetProperty("notes").GetString()!.Length);
        version = kept.GetProperty("updatedAt").GetDateTimeOffset();

        using var cleared = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", version, notes: "   "));
        Assert.Equal(JsonValueKind.Null, (await Ok(cleared)).GetProperty("notes").ValueKind);
    }

    [DbFact]
    public async Task The_audit_row_says_the_notes_changed_and_never_what_they_say()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent, dueOn: Today.AddDays(5));
        const string secret = "the customer's gate code is 4711";

        using var response = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", invoice.UpdatedAt, notes: secret));
        await Ok(response);

        var row = Assert.Single(await AuditFor(invoice.Number));
        Assert.DoesNotContain("4711", row.Data, StringComparison.Ordinal);
        var data = JsonNode.Parse(row.Data)!.AsObject();
        Assert.True(data["notesChanged"]!.GetValue<bool>());
        Assert.Equal("Sent", data["from"]!.GetValue<string>());
        Assert.Equal("Sent", data["to"]!.GetValue<string>());
    }

    [DbFact]
    public async Task A_patch_body_that_is_not_json_or_has_the_wrong_types_is_refused()
    {
        var (session, _) = await SignedIn();
        var invoice = await SeedInvoice(Site.Lan, Token(), InvoiceStatus.Sent);

        using var wrongType = await PatchInvoice(
            session,
            "lan",
            invoice.Number,
            new JsonObject { ["expectedStatus"] = "Sent", ["expectedUpdatedAt"] = "not a date", ["status"] = 5 });
        using var missing = await PatchInvoice(session, "lan", invoice.Number, new JsonObject());

        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
        Assert.Equal(["body", "expectedStatus", "expectedUpdatedAt"], (await ErrorKeys(missing)).Order(StringComparer.Ordinal));
    }
}
