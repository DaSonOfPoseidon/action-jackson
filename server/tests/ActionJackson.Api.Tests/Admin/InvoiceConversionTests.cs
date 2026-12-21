using System.Net;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// A quote becomes an invoice: the conversion, what it refuses, how it races, and what a live invoice does to its quote.
[Collection(InvoiceCollection.Name)]
public class InvoiceConversionTests(SharedAdminHost shared) : InvoiceTestBase(shared)
{
    // ---- who may call ----

    [DbFact]
    public async Task Signed_out_every_invoice_endpoint_is_a_401()
    {
        var session = host.NewSession();
        var id = Guid.NewGuid().ToString();

        using var convert = await Convert(session, "lan", "12345678", ConvertBody("Approved", Base), withToken: false);
        using var list = await session.Get("/api/admin/invoices");
        using var get = await session.Get(InvoicePath("lan", "INV-2026-0001"));
        using var patch = await PatchInvoice(session, "lan", "INV-2026-0001", Edit("Draft", Base, "Sent"), withToken: false);
        using var pay = await Pay(session, "lan", "INV-2026-0001", Payment(Base, 1m), withToken: false);
        using var unpay = await Unpay(session, "lan", "INV-2026-0001", id, Version(Base), withToken: false);

        foreach (var response in new[] { convert, list, get, patch, pay, unpay })
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.Unauthorized);
        }
    }

    [DbFact]
    public async Task A_write_without_the_antiforgery_token_is_a_400_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        var invoice = await SeedInvoice(Site.Lan, Token());

        using var convert = await Convert(session, "lan", quote.Number, ConvertBody("Approved", Base), withToken: false);
        using var patch = await PatchInvoice(session, "lan", invoice.Number, Edit("Sent", Base, notes: "x"), withToken: false);
        using var pay = await Pay(session, "lan", invoice.Number, Payment(Base, 1m), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, convert.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, pay.StatusCode);
        await using var db = Open(Site.Lan);
        Assert.False(await db.Invoices.AnyAsync(row => row.QuoteId == quote.Id));
        Assert.Empty(await StoredPayments(Site.Lan, invoice.Id));
    }

    // ---- a conversion ----

    [DbFact]
    public async Task An_approved_drops_only_quote_becomes_a_draft_invoice_with_its_lines_and_amounts_copied()
    {
        var (session, _) = await SignedIn();
        var catalogItem = Guid.NewGuid();
        await using (var db = Open(Site.Lan))
        {
            db.CatalogItems.Add(new CatalogItem
            {
                Id = catalogItem,
                Code = $"T-{Guid.NewGuid():N}"[..16].ToUpperInvariant(),
                Name = "Copied item",
                Description = "for a test",
                Category = "Tests",
                UnitType = CatalogUnitType.PerUnit,
                UnitLabel = "each",
                Price = 12.34m,
                SortOrder = 9000,
            });
            await db.SaveChangesAsync();
        }

        var catalogLine = Line("Cat6 drop", 3m, 12.34m);
        catalogLine.CatalogItemId = catalogItem;
        var laborLine = Line("Extra labor", 2.5m, 45m, labor: true, hours: 2.5m);
        var quote = await SeedQuote(
            Site.Lan,
            Token(),
            lines: [catalogLine, laborLine],
            subtotal: 149.52m,
            total: 134.57m,
            discountPercent: 10m);

        using var response = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));

        var body = await Ok(response, HttpStatusCode.Created);
        var number = body.GetProperty("invoiceNumber").GetString()!;
        Assert.Matches(@"^INV-2026-\d{4}$", number);
        Assert.Equal($"/api/admin/lan/invoices/{number}", response.Headers.Location?.ToString());
        Assert.Equal("lan", body.GetProperty("site").GetString());
        Assert.Equal(quote.Number, body.GetProperty("quoteNumber").GetString());
        Assert.Equal("Draft", body.GetProperty("status").GetString());
        Assert.Equal(149.52m, Dec(body, "subtotal"));
        Assert.Equal(10m, Dec(body, "discountPercent"));
        Assert.Equal(134.57m, Dec(body, "total"));
        Assert.Equal(0m, Dec(body, "paid"));
        Assert.Equal(134.57m, Dec(body, "balance"));
        Assert.Equal(JsonNodeKind.Null, Kind(body, "issuedOn"));
        Assert.Equal(JsonNodeKind.Null, Kind(body, "dueOn"));
        Assert.Equal(JsonNodeKind.Null, Kind(body, "notes"));
        Assert.Empty(body.GetProperty("payments").EnumerateArray());
        Assert.False(body.GetProperty("canRecordPayment").GetBoolean());
        Assert.False(body.GetProperty("pastDue").GetBoolean());
        Assert.Equal(["Sent", "Cancelled"], body.GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(quote.Name, body.GetProperty("customer").GetProperty("name").GetString());
        Assert.Equal("(555) 123-4567", body.GetProperty("customer").GetProperty("phone").GetString());

        var lines = body.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal("Cat6 drop", lines[0].GetProperty("description").GetString());
        Assert.Equal(catalogItem, lines[0].GetProperty("catalogItemId").GetGuid());
        Assert.Equal(3m, Dec(lines[0], "quantity"));
        Assert.Equal(12.34m, Dec(lines[0], "unitPrice"));
        Assert.Equal(37.02m, Dec(lines[0], "lineTotal"));
        Assert.False(lines[0].GetProperty("isLabor").GetBoolean());
        Assert.Equal("Extra labor", lines[1].GetProperty("description").GetString());
        Assert.True(lines[1].GetProperty("isLabor").GetBoolean());
        Assert.Equal(2.5m, Dec(lines[1], "laborHours"));
        Assert.Equal(112.5m, Dec(lines[1], "lineTotal"));

        // Stored exactly: the same rows in the database, in the quote's order.
        await using var check = Open(Site.Lan);
        var stored = await check.Invoices.Include(i => i.Lines).SingleAsync(i => i.InvoiceNumber == number);
        Assert.Equal(quote.CustomerId, stored.CustomerId);
        Assert.Equal(quote.Id, stored.QuoteId);
        Assert.Equal(10m, stored.Discount);
        Assert.Equal([0, 1], stored.Lines.OrderBy(line => line.SortOrder).Select(line => line.SortOrder));
    }

    [DbFact]
    public async Task An_equipment_line_is_invoiced_at_its_price_and_the_cost_is_not_copied_or_shown()
    {
        var (session, _) = await SignedIn();
        var equipment = Line("Camera kit", 1m, 440m);
        equipment.UnitCost = 400m;
        var quote = await SeedQuote(Site.Lan, Token(), lines: [equipment]);

        using var response = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal(440m, Dec(body, "total"));
        var line = Assert.Single(body.GetProperty("lines").EnumerateArray());
        Assert.Equal((1m, 440m, 440m), (Dec(line, "quantity"), Dec(line, "unitPrice"), Dec(line, "lineTotal")));
        Assert.False(line.GetProperty("isLabor").GetBoolean());
        Assert.DoesNotContain("\"unitCost\"", body.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"fee\"", body.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [DbFact]
    public async Task A_priced_whole_home_quote_is_invoiced_too_and_its_deposit_is_not_copied()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(
            Site.Lan,
            Token(),
            kind: QuoteKinds.WholeHome,
            lines: [Line("Whole-home package", 1m, 2500m)]);
        await using (var db = Open(Site.Lan))
        {
            await db.Quotes.Where(q => q.Id == quote.Id).ExecuteUpdateAsync(set => set.SetProperty(q => q.Deposit, 500m));
        }

        using var response = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal(2500m, Dec(body, "total"));
        Assert.Equal(2500m, Dec(body, "balance"));
        Assert.False(body.TryGetProperty("deposit", out _));
    }

    [DbFact]
    public async Task A_completed_quote_is_invoiced_from_the_lines_it_was_agreed_with()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Car, Token(), QuoteStatus.Completed);

        using var response = await Convert(session, "car", quote.Number, ConvertBody("Completed", quote.UpdatedAt));

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal("car", body.GetProperty("site").GetString());
        Assert.Matches(@"^INV-2026-\d{4}$", body.GetProperty("invoiceNumber").GetString()!);
    }

    [DbFact]
    public async Task A_car_install_quote_priced_by_hand_is_invoiced_and_the_invoice_reads_the_phone_given_with_the_quote()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(
            Site.Car,
            Token(),
            kind: QuoteKinds.CarInstall,
            lines: [Line("Install the head unit", 2m, 50m, labor: true, hours: 2m)],
            customerPhone: null,
            details: """{"customer":{"name":"typed","phone":"(555) 999-0000"},"vehicle":{"year":2019,"make":"Ford","model":"F-150"},"services":["car-audio"],"equipment":"we-supply"}""");

        using var response = await Convert(session, "car", quote.Number, ConvertBody("Approved", quote.UpdatedAt));

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal("car", body.GetProperty("site").GetString());
        Assert.Equal(100m, Dec(body, "total"));
        Assert.Equal("(555) 999-0000", body.GetProperty("customer").GetProperty("phone").GetString());
        var number = body.GetProperty("invoiceNumber").GetString()!;
        using var again = await session.Get(InvoicePath("car", number));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [DbFact]
    public async Task A_stored_existing_panel_line_is_copied_at_no_charge_among_the_others()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(
            Site.Lan,
            Token(),
            lines: [Line("Media panel (existing panel)", 1m, 0m), Line("Cat6 drops", 2m, 25m)]);

        using var response = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));

        var body = await Ok(response, HttpStatusCode.Created);
        var lines = body.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(0m, Dec(lines[0], "unitPrice"));
        Assert.Equal(0m, Dec(lines[0], "lineTotal"));
        Assert.Equal(50m, Dec(body, "total"));
    }

    [DbTheory]
    [InlineData(QuoteStatus.Pending)]
    [InlineData(QuoteStatus.Reviewed)]
    [InlineData(QuoteStatus.Rejected)]
    public async Task A_quote_the_customer_has_not_agreed_to_is_refused_and_not_touched(QuoteStatus status)
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token(), status);

        using var response = await Convert(session, "lan", quote.Number, ConvertBody(status.ToString(), quote.UpdatedAt));

        Assert.Equal("Only an approved quote can be invoiced.", await DetailOf(response, HttpStatusCode.Conflict));
        await using var db = Open(Site.Lan);
        Assert.False(await db.Invoices.AnyAsync(row => row.QuoteId == quote.Id));
        var stored = await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quote.Id);
        Assert.Equal(quote.UpdatedAt, stored.UpdatedAt);
        Assert.Equal(status, stored.Status);
    }

    [DbFact]
    public async Task A_quote_with_no_lines_is_refused_whatever_its_total_says()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token(), kind: QuoteKinds.WholeHome, lines: [], total: 0m);
        var oddTotal = await SeedQuote(Site.Lan, Token(), kind: QuoteKinds.WholeHome, lines: [], total: 300m);

        using var first = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));
        using var second = await Convert(session, "lan", oddTotal.Number, ConvertBody("Approved", oddTotal.UpdatedAt));

        Assert.Equal("Price this quote before invoicing it.", await DetailOf(first, HttpStatusCode.Conflict));
        Assert.Equal("Price this quote before invoicing it.", await DetailOf(second, HttpStatusCode.Conflict));
        await using var db = Open(Site.Lan);
        Assert.False(await db.Invoices.AnyAsync(row => row.QuoteId == quote.Id || row.QuoteId == oddTotal.Id));
    }

    [DbFact]
    public async Task A_quote_whose_only_line_is_a_panel_at_no_charge_is_not_priced_either()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token(), lines: [Line("Media panel (existing panel)", 1m, 0m)]);

        using var response = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));

        Assert.Equal("Price this quote before invoicing it.", await DetailOf(response, HttpStatusCode.Conflict));
        await using var db = Open(Site.Lan);
        Assert.False(await db.Invoices.AnyAsync(row => row.QuoteId == quote.Id));
        Assert.Equal(quote.UpdatedAt, (await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quote.Id)).UpdatedAt);
    }

    [DbFact]
    public async Task A_conversion_from_a_stale_version_or_status_is_a_409_and_makes_nothing()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());

        using var oldVersion = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt.AddSeconds(-1)));
        using var oldStatus = await Convert(session, "lan", quote.Number, ConvertBody("Reviewed", quote.UpdatedAt));

        Assert.Equal("This quote changed since you opened it; reload it.", await DetailOf(oldVersion, HttpStatusCode.Conflict));
        Assert.Equal("This quote changed since you opened it; reload it.", await DetailOf(oldStatus, HttpStatusCode.Conflict));
        await using var db = Open(Site.Lan);
        Assert.False(await db.Invoices.AnyAsync(row => row.QuoteId == quote.Id));
    }

    [DbFact]
    public async Task A_second_conversion_is_a_409_naming_the_first_invoice()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        using var first = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));
        var created = await Ok(first, HttpStatusCode.Created);
        var number = created.GetProperty("invoiceNumber").GetString();
        var again = await GetQuote(session, "lan", quote.Number);

        using var second = await Convert(
            session,
            "lan",
            quote.Number,
            ConvertBody("Approved", again.GetProperty("updatedAt").GetDateTimeOffset()));

        Assert.Equal($"This quote already has invoice {number}.", await DetailOf(second, HttpStatusCode.Conflict));
        await using var db = Open(Site.Lan);
        Assert.Equal(1, await db.Invoices.CountAsync(row => row.QuoteId == quote.Id));

        // The refused conversion left the quote's version as the first conversion made it.
        var after = await GetQuote(session, "lan", quote.Number);
        Assert.Equal(again.GetProperty("updatedAt").GetDateTimeOffset(), after.GetProperty("updatedAt").GetDateTimeOffset());
    }

    [DbFact]
    public async Task Once_the_first_invoice_is_cancelled_the_quote_is_invoiced_again_with_the_next_number()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        using var first = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));
        var firstBody = await Ok(first, HttpStatusCode.Created);
        var firstNumber = firstBody.GetProperty("invoiceNumber").GetString()!;
        using (var cancel = await PatchInvoice(
            session,
            "lan",
            firstNumber,
            Edit("Draft", firstBody.GetProperty("updatedAt").GetDateTimeOffset(), "Cancelled")))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        var freed = await GetQuote(session, "lan", quote.Number);
        Assert.Equal(JsonNodeKind.Null, Kind(freed, "invoice"));
        Assert.True(freed.GetProperty("canInvoice").GetBoolean());

        using var second = await Convert(session, "lan", quote.Number, ConvertBody("Approved", freed.GetProperty("updatedAt").GetDateTimeOffset()));

        var secondBody = await Ok(second, HttpStatusCode.Created);
        var secondNumber = secondBody.GetProperty("invoiceNumber").GetString()!;
        Assert.Equal(int.Parse(firstNumber[^4..]) + 1, int.Parse(secondNumber[^4..]));
        Assert.NotEqual(firstNumber, secondNumber);
    }

    [DbFact]
    public async Task Two_conversions_racing_make_one_invoice_and_use_one_number()
    {
        var (a, _) = await SignedIn();
        var (b, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        var before = await NextCounter(Site.Lan, 2026);

        var results = await Task.WhenAll(
            Convert(a, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt)),
            Convert(b, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt)));
        foreach (var result in results)
        {
            result.Dispose();
        }

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        await using var db = Open(Site.Lan);
        Assert.Equal(1, await db.Invoices.CountAsync(row => row.QuoteId == quote.Id));

        // The counter holds the next number to hand out (no row yet means 1): the winner took one, the loser none.
        Assert.Equal(Math.Max(before, 1) + 1, await NextCounter(Site.Lan, 2026));
    }

    [DbFact]
    public async Task A_conversion_racing_a_move_of_the_quote_never_leaves_an_invoice_on_a_quote_that_is_not_approved()
    {
        for (var round = 0; round < 6; round++)
        {
            var (a, _) = await SignedIn();
            var (b, _) = await SignedIn();
            var quote = await SeedQuote(Site.Lan, Token());
            var move = new JsonObject
            {
                ["expectedStatus"] = "Approved",
                ["expectedUpdatedAt"] = quote.UpdatedAt.ToString("O"),
                ["status"] = round % 2 == 0 ? "Reviewed" : "Rejected",
            };

            var results = await Task.WhenAll(
                Convert(a, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt)),
                b.Send(HttpMethod.Patch, QuotePath("lan", quote.Number), move, withToken: true));
            foreach (var result in results)
            {
                result.Dispose();
            }

            await using var db = Open(Site.Lan);
            var stored = await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quote.Id);
            var invoices = await db.Invoices.CountAsync(row => row.QuoteId == quote.Id);
            var codes = results.Select(r => r.StatusCode).Order().ToList();

            // Exactly one of the two won: the same version cannot be used twice.
            Assert.Contains(HttpStatusCode.Conflict, codes);
            if (invoices == 1)
            {
                Assert.Equal(QuoteStatus.Approved, stored.Status);
            }
            else
            {
                Assert.Equal(0, invoices);
                Assert.NotEqual(QuoteStatus.Approved, stored.Status);
            }
        }
    }

    [DbFact]
    public async Task A_conversion_that_is_refused_does_not_use_up_a_number()
    {
        var (session, _) = await SignedIn();
        var pending = await SeedQuote(Site.Lan, Token(), QuoteStatus.Pending);
        var unpriced = await SeedQuote(Site.Lan, Token(), kind: QuoteKinds.WholeHome, lines: [], total: 0m);
        var ok = await SeedQuote(Site.Lan, Token());
        var before = await NextCounter(Site.Lan, 2026);

        using var refusedA = await Convert(session, "lan", pending.Number, ConvertBody("Pending", pending.UpdatedAt));
        using var refusedB = await Convert(session, "lan", unpriced.Number, ConvertBody("Approved", unpriced.UpdatedAt));
        Assert.Equal(before, await NextCounter(Site.Lan, 2026));

        using var made = await Convert(session, "lan", ok.Number, ConvertBody("Approved", ok.UpdatedAt));
        var body = await Ok(made, HttpStatusCode.Created);

        Assert.Equal(Math.Max(before, 1) + 1, await NextCounter(Site.Lan, 2026));
        Assert.Equal(Math.Max(before, 1), int.Parse(body.GetProperty("invoiceNumber").GetString()![^4..]));
    }

    [DbFact]
    public async Task The_number_is_counted_per_site_and_says_the_Chicago_year()
    {
        var (session, _) = await SignedIn();
        var lan = await SeedQuote(Site.Lan, Token());
        var car = await SeedQuote(Site.Car, Token());
        using var lanResponse = await Convert(session, "lan", lan.Number, ConvertBody("Approved", lan.UpdatedAt));
        using var carResponse = await Convert(session, "car", car.Number, ConvertBody("Approved", car.UpdatedAt));
        var lanNumber = (await Ok(lanResponse, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;
        var carNumber = (await Ok(carResponse, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;

        Assert.StartsWith("INV-2026-", lanNumber);
        Assert.StartsWith("INV-2026-", carNumber);
        Assert.True(await NextCounter(Site.Lan, 2026) > 1);
        Assert.True(await NextCounter(Site.Car, 2026) > 1);
        await using var core = database.Core();
        Assert.Equal(2, await core.NumberCounters.CountAsync(row => row.Kind == "invoice" && row.Year == 2026));
    }

    // 23:30 on New Year's Eve in Chicago is already 05:30 on 1 January in UTC: the number says 2026, and an hour later 2027.
    // This test moves the host's clock and puts it back; the tests of a class run one after the other.
    [DbFact]
    public async Task An_invoice_made_late_on_New_Years_Eve_in_Chicago_is_numbered_for_that_year()
    {
        var start = host.Time.GetUtcNow();
        try
        {
            host.Time.Set(new DateTimeOffset(2027, 1, 1, 5, 30, 0, TimeSpan.Zero));
            var (session, _) = await SignedIn();
            var late = await SeedQuote(Site.Lan, Token());
            using var lateResponse = await Convert(session, "lan", late.Number, ConvertBody("Approved", late.UpdatedAt));
            var lateNumber = (await Ok(lateResponse, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;

            host.Time.Set(new DateTimeOffset(2027, 1, 1, 6, 30, 0, TimeSpan.Zero));
            var next = await SeedQuote(Site.Lan, Token());
            using var nextResponse = await Convert(session, "lan", next.Number, ConvertBody("Approved", next.UpdatedAt));
            var nextNumber = (await Ok(nextResponse, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;

            Assert.StartsWith("INV-2026-", lateNumber);
            Assert.Equal("INV-2027-0001", nextNumber);
        }
        finally
        {
            host.Time.Set(start);
        }
    }

    [DbFact]
    public async Task A_conversion_is_audited_with_the_quote_number_and_the_total_only()
    {
        var (session, email) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        using var response = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));
        var number = (await Ok(response, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;

        var rows = await AuditFor(number);

        var row = Assert.Single(rows);
        Assert.Equal("invoice-create", row.Action);
        Assert.Equal(Site.Lan, row.Site);
        Assert.Equal(email, row.Actor);
        var data = JsonNode.Parse(row.Data)!.AsObject();
        Assert.Equal(quote.Number, data["quoteNumber"]!.GetValue<string>());
        Assert.Equal(50m, data["total"]!.GetValue<decimal>());
        Assert.Equal(2, data.Count);
    }

    [DbTheory]
    [InlineData("main", "12345678")]
    [InlineData("LAN", "12345678")]
    [InlineData("lan", "1234567")]
    [InlineData("lan", "123456789")]
    [InlineData("lan", "1234567a")]
    [InlineData("lan", "99999999")]
    public async Task A_route_that_is_not_a_quote_of_a_business_site_is_a_404(string site, string number)
    {
        var (session, _) = await SignedIn();

        using var response = await Convert(session, site, number, ConvertBody("Approved", Base));

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_lan_quote_is_unknown_on_the_car_route()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());

        using var response = await Convert(session, "car", quote.Number, ConvertBody("Approved", quote.UpdatedAt));

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        await using var db = Open(Site.Lan);
        Assert.False(await db.Invoices.AnyAsync(row => row.QuoteId == quote.Id));
    }

    [DbFact]
    public async Task A_conversion_body_without_the_version_is_a_400()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());

        using var response = await Convert(session, "lan", quote.Number, new JsonObject());

        Assert.Equal(["expectedStatus", "expectedUpdatedAt"], (await ErrorKeys(response)).Order());
    }

    // ---- the quote with an invoice ----

    [DbFact]
    public async Task The_quote_detail_says_whether_it_can_be_invoiced_and_shows_its_live_invoice()
    {
        var (session, _) = await SignedIn();
        var pending = await SeedQuote(Site.Lan, Token(), QuoteStatus.Pending);
        var unpriced = await SeedQuote(Site.Lan, Token(), kind: QuoteKinds.WholeHome, lines: [], total: 0m);
        var ready = await SeedQuote(Site.Lan, Token());
        var completed = await SeedQuote(Site.Car, Token(), QuoteStatus.Completed);

        Assert.False((await GetQuote(session, "lan", pending.Number)).GetProperty("canInvoice").GetBoolean());
        Assert.False((await GetQuote(session, "lan", unpriced.Number)).GetProperty("canInvoice").GetBoolean());
        Assert.True((await GetQuote(session, "lan", ready.Number)).GetProperty("canInvoice").GetBoolean());
        Assert.True((await GetQuote(session, "car", completed.Number)).GetProperty("canInvoice").GetBoolean());
        Assert.Equal(JsonNodeKind.Null, Kind(await GetQuote(session, "lan", ready.Number), "invoice"));

        using var made = await Convert(session, "lan", ready.Number, ConvertBody("Approved", ready.UpdatedAt));
        var number = (await Ok(made, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;

        var after = await GetQuote(session, "lan", ready.Number);
        Assert.False(after.GetProperty("canInvoice").GetBoolean());
        Assert.Equal(number, after.GetProperty("invoice").GetProperty("invoiceNumber").GetString());
        Assert.Equal("Draft", after.GetProperty("invoice").GetProperty("status").GetString());
    }

    [DbFact]
    public async Task A_quote_with_a_live_invoice_may_only_be_completed()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        using var made = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));
        var number = (await Ok(made, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;
        var detail = await GetQuote(session, "lan", quote.Number);
        var version = detail.GetProperty("updatedAt").GetDateTimeOffset();

        Assert.Equal(["Completed"], detail.GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));

        foreach (var target in new[] { "Reviewed", "Rejected", "Pending" })
        {
            using var refused = await session.Send(
                HttpMethod.Patch,
                QuotePath("lan", quote.Number),
                new JsonObject { ["expectedStatus"] = "Approved", ["expectedUpdatedAt"] = version.ToString("O"), ["status"] = target },
                withToken: true);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var sentence = await DetailOf(refused, HttpStatusCode.Conflict);
            Assert.True(
                sentence == $"This quote has invoice {number}. Cancel the invoice first."
                || sentence.StartsWith("This quote is approved, so it can't move to", StringComparison.Ordinal),
                sentence);
        }

        // Nothing moved, not even the version.
        var unchanged = await GetQuote(session, "lan", quote.Number);
        Assert.Equal("Approved", unchanged.GetProperty("status").GetString());
        Assert.Equal(version, unchanged.GetProperty("updatedAt").GetDateTimeOffset());

        using var complete = await session.Send(
            HttpMethod.Patch,
            QuotePath("lan", quote.Number),
            new JsonObject { ["expectedStatus"] = "Approved", ["expectedUpdatedAt"] = version.ToString("O"), ["status"] = "Completed" },
            withToken: true);
        var completed = await Ok(complete);
        Assert.Equal("Completed", completed.GetProperty("status").GetString());
        Assert.Empty(completed.GetProperty("allowedStatuses").EnumerateArray());
        Assert.Equal(number, completed.GetProperty("invoice").GetProperty("invoiceNumber").GetString());
    }

    [DbFact]
    public async Task Moving_to_reviewed_names_the_invoice_to_cancel_first()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        using var made = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));
        var number = (await Ok(made, HttpStatusCode.Created)).GetProperty("invoiceNumber").GetString()!;
        var version = (await GetQuote(session, "lan", quote.Number)).GetProperty("updatedAt").GetDateTimeOffset();

        using var refused = await session.Send(
            HttpMethod.Patch,
            QuotePath("lan", quote.Number),
            new JsonObject { ["expectedStatus"] = "Approved", ["expectedUpdatedAt"] = version.ToString("O"), ["status"] = "Reviewed" },
            withToken: true);

        Assert.Equal($"This quote has invoice {number}. Cancel the invoice first.", await DetailOf(refused, HttpStatusCode.Conflict));
    }

    [DbFact]
    public async Task A_cancelled_invoice_lets_the_quote_move_freely_again()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        using var made = await Convert(session, "lan", quote.Number, ConvertBody("Approved", quote.UpdatedAt));
        var invoice = await Ok(made, HttpStatusCode.Created);
        using (var cancel = await PatchInvoice(
            session,
            "lan",
            invoice.GetProperty("invoiceNumber").GetString()!,
            Edit("Draft", invoice.GetProperty("updatedAt").GetDateTimeOffset(), "Cancelled")))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        var detail = await GetQuote(session, "lan", quote.Number);

        Assert.Equal(JsonNodeKind.Null, Kind(detail, "invoice"));
        Assert.Equal(["Reviewed", "Rejected", "Completed"], detail.GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetString()));
        using var back = await session.Send(
            HttpMethod.Patch,
            QuotePath("lan", quote.Number),
            new JsonObject
            {
                ["expectedStatus"] = "Approved",
                ["expectedUpdatedAt"] = detail.GetProperty("updatedAt").GetDateTimeOffset().ToString("O"),
                ["status"] = "Reviewed",
            },
            withToken: true);
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
    }

    private static JsonNodeKind Kind(System.Text.Json.JsonElement element, string name) =>
        element.GetProperty(name).ValueKind == System.Text.Json.JsonValueKind.Null ? JsonNodeKind.Null : JsonNodeKind.Value;

    internal enum JsonNodeKind
    {
        Null,
        Value,
    }
}
