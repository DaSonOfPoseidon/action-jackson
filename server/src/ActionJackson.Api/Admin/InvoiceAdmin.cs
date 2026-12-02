using System.Globalization;
using System.Security.Claims;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ActionJackson.Api.Admin;

// One row of the list: enough to find an invoice and see where it stands. Paid and Balance come from the one query
// that sums the payments (InvoiceData), never from a stored column. PastDue is Core's rule.
public sealed record InvoiceListItem(
    string Site,
    string InvoiceNumber,
    string QuoteNumber,
    string Status,
    string CustomerName,
    decimal Total,
    decimal Paid,
    decimal Balance,
    DateOnly? IssuedOn,
    DateOnly? DueOn,
    bool PastDue,
    DateTimeOffset CreatedAt);

public sealed record InvoicePage(IReadOnlyList<InvoiceListItem> Items, string? Next);

public sealed record InvoiceLineView(
    Guid Id,
    Guid? CatalogItemId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    bool IsLabor,
    decimal? LaborHours);

public sealed record PaymentView(
    Guid Id,
    decimal Amount,
    DateOnly PaidOn,
    string Method,
    string? Reference,
    string? Note,
    DateTimeOffset CreatedAt);

// DiscountPercent is the quote's discount percent, copied (the column is `discount`). Every amount is stored or
// summed by the API: the page does no arithmetic.
public sealed record InvoiceDetail(
    string Site,
    string InvoiceNumber,
    string QuoteNumber,
    string Status,
    QuoteCustomerView Customer,
    IReadOnlyList<InvoiceLineView> Lines,
    decimal Subtotal,
    decimal DiscountPercent,
    decimal Total,
    decimal Paid,
    decimal Balance,
    DateOnly? IssuedOn,
    DateOnly? DueOn,
    string? Notes,
    IReadOnlyList<PaymentView> Payments,
    IReadOnlyList<string> AllowedStatuses,
    bool CanRecordPayment,
    bool CanEditDueDate,
    bool PastDue,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

// The admin's view of the invoices of the business sites, and the conversion of a quote into one. A list reads every
// site it names, each through that site's own context and never in one query; every other call names exactly one
// site, taken from the route and checked against the two business sites. The route's site and number, every query
// value and every body are untrusted. The status workflow, the due-date bounds, Chicago's today and the balance live
// in Core and are only asked here, and the paid sum is one query (InvoiceData).
//
// Every write is one transaction across the site's schema and core, and lands only while the row it changes is still
// the one the admin saw (its updated_at, which every write moves). The conditional UPDATE takes the row's lock first,
// so two writes from one version take turns and the second finds nothing to update, and what is read after it (the
// balance, the live invoice) is read under that lock. A refusal after the UPDATE is thrown, which rolls the
// transaction back: a refused write changes nothing, not even a version or a document number.
public sealed class InvoiceAdmin(
    IServiceProvider services,
    CoreDbContext core,
    AdminAudit audit,
    NumberAllocator numbers,
    TimeProvider clock)
{
    private const string NotFoundSentence = "There is no such invoice.";
    private const string QuoteNotFoundSentence = "There is no such quote.";
    private const string ChangedSentence = "This invoice changed since you opened it; reload it.";
    private const string QuoteChangedSentence = "This quote changed since you opened it; reload it.";
    private const string NothingSentence = "Nothing to change: the status, the due date and the notes are what they already were.";

    // Chicago's calendar date now: the business's today, never the UTC one.
    private DateOnly Today() => BusinessTime.LocalDate(clock.GetUtcNow());

    public async Task<IResult> ListAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        // A parameter given twice reads as "lan,car", which no value matches: a 400, not a guess.
        var errors = InvoiceListQueryValidator.Validate(
            query["site"].ToString(),
            query["status"].ToString(),
            query["q"].ToString(),
            query["limit"].ToString(),
            query["before"].ToString(),
            out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var today = Today();
        var rows = new List<(Site Site, InvoiceListItem Item)>();
        foreach (var site in BusinessSites.All.Where(site => parsed!.Site is null || parsed.Site == site))
        {
            var db = SiteDbContexts.For(services, site);
            // The page's rows and their paid sums come from one snapshot, so a payment meanwhile cannot make a row's balance and
            // status disagree.
            var siteItems = await ReadSnapshot.ExecuteAsync(db, ct => ReadSiteAsync(db, parsed!, today, ct), cancellationToken);
            foreach (var item in siteItems)
            {
                rows.Add((site, item));
            }
        }

        // The order every page and the cursor agree on: newest first, then the site's name, then the number high to
        // low. Ordinal everywhere (the database side compares with the "C" collation), so no locale ever matters.
        var ordered = rows
            .OrderByDescending(row => row.Item.CreatedAt)
            .ThenBy(row => row.Site.Schema(), StringComparer.Ordinal)
            .ThenByDescending(row => row.Item.InvoiceNumber, StringComparer.Ordinal)
            .ToList();

        // Each site gave up to limit + 1 rows: more than limit here means a next page exists.
        var items = ordered.Take(parsed!.Limit).ToList();
        string? next = null;
        if (ordered.Count > parsed.Limit)
        {
            var last = items[^1];
            next = new InvoiceCursor(last.Item.CreatedAt, last.Site, last.Item.InvoiceNumber).Encode();
        }

        return Results.Json(new InvoicePage([.. items.Select(row => row.Item)], next));
    }

    public async Task<IResult> GetAsync(string site, string invoiceNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, invoiceNumber, out var parsedSite))
        {
            return NotFound();
        }

        var detail = await FindAsync(parsedSite, invoiceNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // POST /api/admin/{site}/quotes/{quoteNumber}/invoice: the quote's lines and amounts, copied and never priced again.
    public async Task<IResult> ConvertAsync(string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!QuoteAdmin.TryRoute(site, quoteNumber, out var parsedSite))
        {
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: QuoteNotFoundSentence);
        }

        var (input, failure) = await JsonBody.ReadAsync<InvoiceConvertInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = InvoiceConvertValidator.Validate(input, out var convert);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        string? created = null;
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            async token =>
            {
                var (result, number) = await CreateAsync(db, parsedSite, quoteNumber, convert!, actor, ip, token);
                created = number;
                return result;
            },
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, created!, cancellationToken);
        return detail is null
            ? NotFound()
            : Results.Created($"/api/admin/{parsedSite.Schema()}/invoices/{created}", detail);
    }

    public async Task<IResult> PatchAsync(string site, string invoiceNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, invoiceNumber, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<InvoicePatchInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = InvoicePatchValidator.Validate(input, out var patch);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => UpdateAsync(db, parsedSite, invoiceNumber, patch!, actor, ip, token),
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, invoiceNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    public async Task<IResult> AddPaymentAsync(string site, string invoiceNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, invoiceNumber, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<PaymentInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = PaymentValidator.Validate(input, Today(), out var payment);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => RecordPaymentAsync(db, parsedSite, invoiceNumber, payment!, actor, ip, token),
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, invoiceNumber, cancellationToken);
        return detail is null
            ? NotFound()
            : Results.Created($"/api/admin/{parsedSite.Schema()}/invoices/{invoiceNumber}", detail);
    }

    public async Task<IResult> RemovePaymentAsync(
        string site,
        string invoiceNumber,
        string paymentId,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, invoiceNumber, out var parsedSite)
            || !Guid.TryParseExact(paymentId, "D", out var id)
            || id == Guid.Empty)
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<PaymentRemoveInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = PaymentRemoveValidator.Validate(input, out var expectedAt);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => DeletePaymentAsync(db, parsedSite, invoiceNumber, id, expectedAt, actor, ip, token),
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, invoiceNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // Inside the transaction. Returns the refusal (and no number), or null and the new invoice's number.
    private async Task<(IResult? Refusal, string? Number)> CreateAsync(
        BusinessDbContext db,
        Site site,
        string quoteNumber,
        InvoiceConvert convert,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var quote = await db.Quotes
            .AsNoTracking()
            .Where(row => row.QuoteNumber == quoteNumber)
            .Select(row => new
            {
                row.Id,
                row.CustomerId,
                row.Status,
                row.Subtotal,
                row.DiscountPercent,
                row.Total,
                row.UpdatedAt,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (quote is null)
        {
            return (Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: QuoteNotFoundSentence), null);
        }

        // The version the admin saw, as the database holds it (timestamptz, so UTC, to the microsecond).
        var expectedAt = convert.ExpectedUpdatedAt.ToUniversalTime();
        if (quote.Status != convert.Expected || quote.UpdatedAt != expectedAt)
        {
            return (Conflict(QuoteChangedSentence), null);
        }

        // The quote's own conditional UPDATE takes its row's lock first: a quote move and another conversion each
        // take it too, so they take turns, and what is read below is read under it. A quote's lines change only
        // through the same lock. The version moves because the quote's page now has an invoice to show.
        var now = AdminWrite.Stepped(clock.GetUtcNow(), quote.UpdatedAt);
        var rows = await db.Quotes
            .Where(row => row.QuoteNumber == quoteNumber && row.Status == convert.Expected && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.UpdatedAt, now), cancellationToken);
        if (rows == 0)
        {
            return (Conflict(QuoteChangedSentence), null);
        }

        if (!QuoteWorkflow.CanInvoice(quote.Status))
        {
            throw new AdminRefusedException(Conflict("Only an approved quote can be invoiced."));
        }

        var lines = await db.QuoteLines
            .AsNoTracking()
            .Where(line => line.QuoteId == quote.Id)
            .OrderBy(line => line.SortOrder)
            .ThenBy(line => line.Id)
            .ToListAsync(cancellationToken);

        // A whole-home quote waiting for its survey has no lines and a total of 0, which is no price: it is never
        // turned into an invoice for nothing.
        if (lines.Count == 0 || quote.Total <= 0m)
        {
            throw new AdminRefusedException(Conflict("Price this quote before invoicing it."));
        }

        if (await InvoiceData.LiveInvoiceAsync(db, quote.Id, cancellationToken) is { } existing)
        {
            throw new AdminRefusedException(Conflict(string.Format(CultureInfo.InvariantCulture, "This quote already has invoice {0}.", existing.Number)));
        }

        // From the counter, in this transaction: a rollback gives the number back. The year is Chicago's.
        var number = await numbers.NextInvoiceNumberAsync(site, InvoiceRules.NumberYear(clock.GetUtcNow()), cancellationToken);

        // The quote's stored amounts and lines, exactly. Nothing is priced or rounded here.
        var invoice = new Invoice
        {
            InvoiceNumber = number,
            QuoteId = quote.Id,
            CustomerId = quote.CustomerId,
            Status = InvoiceStatus.Draft,
            Subtotal = quote.Subtotal,
            Discount = quote.DiscountPercent,
            Total = quote.Total,
            CreatedAt = now,
            UpdatedAt = now,
        };
        foreach (var line in lines)
        {
            invoice.Lines.Add(new InvoiceLine
            {
                CatalogItemId = line.CatalogItemId,
                Description = line.Description,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                LineTotal = line.LineTotal,
                IsLabor = line.IsLabor,
                LaborHours = line.LaborHours,
                SortOrder = line.SortOrder,
            });
        }

        db.Invoices.Add(invoice);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ix_invoices_quote_id" })
        {
            // The partial unique index is the backstop for the check above.
            throw new AdminRefusedException(Conflict("This quote already has an invoice."));
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.InvoiceCreate,
            AuditActions.InvoiceEntity,
            number,
            actor,
            ip,
            new { quoteNumber, total = quote.Total },
            cancellationToken);
        return (null, number);
    }

    // Inside the transaction. Returns the refusal, or null once the change is written.
    private async Task<IResult?> UpdateAsync(
        BusinessDbContext db,
        Site site,
        string invoiceNumber,
        InvoicePatch patch,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var current = await db.Invoices
            .AsNoTracking()
            .Where(row => row.InvoiceNumber == invoiceNumber)
            .Select(row => new
            {
                row.Id,
                row.Status,
                row.IssuedOn,
                row.DueOn,
                row.Notes,
                row.UpdatedAt,
                HasPayments = db.Payments.Any(payment => payment.InvoiceId == row.Id),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var expectedAt = patch.ExpectedUpdatedAt.ToUniversalTime();
        if (current.Status != patch.Expected || current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        var today = Today();
        var moves = patch.To is { } target && target != patch.Expected;
        var to = moves ? patch.To!.Value : patch.Expected;

        // The due date the invoice would have: the request's, or the stored one.
        var dueOn = patch.DueOn ?? current.DueOn;
        var dueChanged = patch.DueOn is { } sent && sent != current.DueOn;
        if (dueChanged && !InvoiceRules.CanEditDueDate(patch.Expected))
        {
            return Conflict($"The due date of a {patch.Expected.ToString().ToLowerInvariant()} invoice can't be changed.");
        }

        // The due date the invoice would have is checked whenever it is sent or changed: a draft sent with the due date it
        // already had is issued today, and that stored date may by now be before today. An invoice is issued the day it is
        // sent, so a draft's due date is measured from today, an issued one's from the day it was issued.
        var sendsDraft = moves && patch.Expected == InvoiceStatus.Draft && to == InvoiceStatus.Sent;
        if ((dueChanged || sendsDraft) && dueOn is { } checkedDue)
        {
            var issued = patch.Expected == InvoiceStatus.Draft ? today : current.IssuedOn ?? today;
            if (InvoiceRules.DueDateRefusal(checkedDue, issued) is { } bad)
            {
                return DueProblem(bad);
            }
        }

        if (moves)
        {
            var move = InvoiceWorkflow.Check(patch.Expected, to, dueOn, today, current.HasPayments);
            if (!move.Allowed)
            {
                return move.Refusal == InvoiceMoveRefusal.NeedsDueDate ? DueProblem(move.Sentence!) : Conflict(move.Sentence!);
            }
        }

        var notesChanged = patch.SetNotes && patch.Notes != current.Notes;
        if (!moves && !dueChanged && !notesChanged)
        {
            return Conflict(NothingSentence);
        }

        // Sending a draft issues it, on Chicago's today.
        var issuedOn = sendsDraft ? today : current.IssuedOn;
        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.Invoices
            .Where(row => row.InvoiceNumber == invoiceNumber && row.Status == patch.Expected && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set =>
                {
                    set.SetProperty(row => row.UpdatedAt, now);
                    set.SetProperty(row => row.Status, to);
                    set.SetProperty(row => row.IssuedOn, issuedOn);
                    set.SetProperty(row => row.DueOn, dueOn);
                    if (patch.SetNotes)
                    {
                        set.SetProperty(row => row.Notes, patch.Notes);
                    }
                },
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        // Who, what and which way: never the notes' text.
        await audit.WriteForSiteAsync(
            site,
            AuditActions.InvoiceUpdate,
            AuditActions.InvoiceEntity,
            invoiceNumber,
            actor,
            ip,
            new
            {
                from = patch.Expected.ToString(),
                to = to.ToString(),
                fromDueOn = current.DueOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                toDueOn = dueOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                notesChanged,
            },
            cancellationToken);
        return null;
    }

    // Inside the transaction. Returns the refusal, or null once the payment is written.
    private async Task<IResult?> RecordPaymentAsync(
        BusinessDbContext db,
        Site site,
        string invoiceNumber,
        PaymentRequest payment,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var current = await db.Invoices
            .AsNoTracking()
            .Where(row => row.InvoiceNumber == invoiceNumber)
            .Select(row => new { row.Id, row.Status, row.Total, row.UpdatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var expectedAt = payment.ExpectedUpdatedAt.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        if (!InvoiceRules.CanRecordPayment(current.Status))
        {
            return Conflict(current.Status switch
            {
                InvoiceStatus.Draft => "Send the invoice before recording a payment.",
                InvoiceStatus.Paid => "This invoice is already paid.",
                _ => "This invoice is cancelled, so it takes no payments.",
            });
        }

        // The invoice's own conditional UPDATE takes its row's lock first, so two payments from one version take turns
        // and the second finds nothing to update; the balance below is read under that lock, so two payments from two
        // fresh versions can never take it below 0.
        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.Invoices
            .Where(row => row.InvoiceNumber == invoiceNumber && row.Status == current.Status && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.UpdatedAt, now), cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        var balance = InvoiceRules.Balance(current.Total, await InvoiceData.PaidAsync(db, current.Id, cancellationToken));
        if (payment.Amount > balance)
        {
            throw new AdminRefusedException(Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["amount"] = [$"The payment is more than the balance of ${balance.ToString("N2", CultureInfo.InvariantCulture)}."],
            }));
        }

        db.Payments.Add(new Payment
        {
            InvoiceId = current.Id,
            Amount = payment.Amount,
            PaidOn = payment.PaidOn,
            Method = payment.Method,
            Reference = payment.Reference,
            Note = payment.Note,
            CreatedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);

        // A payment that is exactly the balance settles the invoice, in this transaction.
        var remaining = InvoiceRules.Balance(balance, payment.Amount);
        var settled = remaining == 0m;
        if (settled)
        {
            await db.Invoices
                .Where(row => row.Id == current.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, InvoiceStatus.Paid), cancellationToken);
        }

        // The amount, the way and what is left: never the reference or the note.
        await audit.WriteForSiteAsync(
            site,
            AuditActions.PaymentAdd,
            AuditActions.InvoiceEntity,
            invoiceNumber,
            actor,
            ip,
            new { amount = payment.Amount, method = payment.Method.ToString(), balance = remaining, settled },
            cancellationToken);
        return null;
    }

    // Inside the transaction. Returns the refusal, or null once the payment is gone.
    private async Task<IResult?> DeletePaymentAsync(
        BusinessDbContext db,
        Site site,
        string invoiceNumber,
        Guid paymentId,
        DateTimeOffset expectedUpdatedAt,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var current = await db.Invoices
            .AsNoTracking()
            .Where(row => row.InvoiceNumber == invoiceNumber)
            .Select(row => new { row.Id, row.Status, row.DueOn, row.UpdatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        // Only this invoice's own payments: another invoice's id is as unknown as a made-up one.
        var payment = await db.Payments
            .AsNoTracking()
            .Where(row => row.Id == paymentId && row.InvoiceId == current.Id)
            .Select(row => new { row.Amount, row.Method })
            .SingleOrDefaultAsync(cancellationToken);
        if (payment is null)
        {
            return NotFound("There is no such payment.");
        }

        var expectedAt = expectedUpdatedAt.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        if (current.Status is not (InvoiceStatus.Sent or InvoiceStatus.Overdue or InvoiceStatus.Paid))
        {
            return Conflict("This invoice takes no changes to its payments.");
        }

        // A Paid invoice has a balance again: Overdue past its due date, else Sent.
        var status = current.Status == InvoiceStatus.Paid
            ? InvoiceWorkflow.SettledAfterRemoval(current.DueOn, Today())
            : current.Status;
        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.Invoices
            .Where(row => row.InvoiceNumber == invoiceNumber && row.Status == current.Status && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set => set.SetProperty(row => row.UpdatedAt, now).SetProperty(row => row.Status, status),
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        await db.Payments.Where(row => row.Id == paymentId).ExecuteDeleteAsync(cancellationToken);

        await audit.WriteForSiteAsync(
            site,
            AuditActions.PaymentRemove,
            AuditActions.InvoiceEntity,
            invoiceNumber,
            actor,
            ip,
            new { amount = payment.Amount, method = payment.Method.ToString() },
            cancellationToken);
        return null;
    }

    // The query of one site. Up to limit + 1 rows, so the caller can tell whether another page exists.
    private static async Task<List<InvoiceListItem>> ReadSiteAsync(
        BusinessDbContext db,
        InvoiceListQuery query,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var rows =
            from i in db.Invoices.AsNoTracking()
            join c in db.Customers.AsNoTracking() on i.CustomerId equals c.Id
            join q in db.Quotes.AsNoTracking() on i.QuoteId equals q.Id
            select new
            {
                i.Id,
                i.InvoiceNumber,
                q.QuoteNumber,
                i.Status,
                CustomerName = c.Name,
                c.Email,
                i.Total,
                i.IssuedOn,
                i.DueOn,
                i.CreatedAt,
            };

        if (query.Status is { } status)
        {
            rows = rows.Where(row => row.Status == status);
        }

        if (query.Search is { } text)
        {
            // The search is text, not a pattern: %, _ and \ are escaped and so match themselves.
            var pattern = $"%{AdminText.EscapeLike(text)}%";
            rows = rows.Where(row =>
                EF.Functions.ILike(row.CustomerName, pattern, "\\")
                || EF.Functions.ILike(row.Email, pattern, "\\")
                || EF.Functions.ILike(row.InvoiceNumber, pattern, "\\")
                || EF.Functions.ILike(row.QuoteNumber, pattern, "\\"));
        }

        if (query.Before is { } cursor)
        {
            var at = cursor.CreatedAt;
            var number = cursor.InvoiceNumber;
            var order = string.CompareOrdinal(db.Site.Schema(), cursor.Site.Schema());

            // Strictly after the cursor row in (created at desc, site asc, number desc), the number compared bytewise.
            rows = order switch
            {
                < 0 => rows.Where(row => row.CreatedAt < at),
                > 0 => rows.Where(row => row.CreatedAt <= at),
                _ => rows.Where(row => row.CreatedAt < at
                    || (row.CreatedAt == at && EF.Functions.Collate(row.InvoiceNumber, "C").CompareTo(number) < 0)),
            };
        }

        var site = db.Site.Schema();
        var found = await rows
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => EF.Functions.Collate(row.InvoiceNumber, "C"))
            .Take(query.Limit + 1)
            .ToListAsync(cancellationToken);

        var paid = await InvoiceData.PaidAsync(db, [.. found.Select(row => row.Id)], cancellationToken);
        return
        [
            .. found.Select(row =>
            {
                var paidSoFar = paid.GetValueOrDefault(row.Id);
                var balance = InvoiceRules.Balance(row.Total, paidSoFar);
                return new InvoiceListItem(
                    site,
                    row.InvoiceNumber,
                    row.QuoteNumber,
                    row.Status.ToString(),
                    row.CustomerName,
                    row.Total,
                    paidSoFar,
                    balance,
                    row.IssuedOn,
                    row.DueOn,
                    InvoiceRules.IsPastDue(row.Status, balance, row.DueOn, today),
                    row.CreatedAt);
            }),
        ];
    }

    // The detail is several queries (the invoice, its lines, its payments, their sum): one snapshot, so a payment recorded or
    // removed meanwhile cannot give a Paid invoice with a balance, or a ledger that is not what the paid amount adds up.
    private async Task<InvoiceDetail?> FindAsync(Site site, string invoiceNumber, CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        return await ReadSnapshot.ExecuteAsync(db, ct => ReadDetailAsync(db, site, invoiceNumber, ct), cancellationToken);
    }

    private async Task<InvoiceDetail?> ReadDetailAsync(BusinessDbContext db, Site site, string invoiceNumber, CancellationToken cancellationToken)
    {
        var row = await db.Invoices.AsNoTracking().Where(invoice => invoice.InvoiceNumber == invoiceNumber).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var customer = await db.Customers.AsNoTracking().Where(c => c.Id == row.CustomerId).SingleAsync(cancellationToken);
        var quote = await db.Quotes
            .AsNoTracking()
            .Where(q => q.Id == row.QuoteId)
            .Select(q => new { q.QuoteNumber, q.Details })
            .SingleAsync(cancellationToken);
        var lines = await db.InvoiceLines
            .AsNoTracking()
            .Where(line => line.InvoiceId == row.Id)
            .OrderBy(line => line.SortOrder)
            .ThenBy(line => line.Id)
            .ToListAsync(cancellationToken);

        // Oldest first.
        var payments = await db.Payments
            .AsNoTracking()
            .Where(payment => payment.InvoiceId == row.Id)
            .OrderBy(payment => payment.PaidOn)
            .ThenBy(payment => payment.CreatedAt)
            .ThenBy(payment => payment.Id)
            .ToListAsync(cancellationToken);

        var today = Today();
        var paid = await InvoiceData.PaidAsync(db, row.Id, cancellationToken);
        var balance = InvoiceRules.Balance(row.Total, paid);
        return new InvoiceDetail(
            site.Schema(),
            row.InvoiceNumber,
            quote.QuoteNumber,
            row.Status.ToString(),
            QuoteAdmin.ViewCustomer(customer, quote.Details),
            [
                .. lines.Select(line => new InvoiceLineView(
                    line.Id,
                    line.CatalogItemId,
                    line.Description,
                    line.Quantity,
                    line.UnitPrice,
                    line.LineTotal,
                    line.IsLabor,
                    line.LaborHours)),
            ],
            row.Subtotal,
            row.Discount,
            row.Total,
            paid,
            balance,
            row.IssuedOn,
            row.DueOn,
            row.Notes,
            [.. payments.Select(payment => new PaymentView(payment.Id, payment.Amount, payment.PaidOn, payment.Method.ToString(), payment.Reference, payment.Note, payment.CreatedAt))],
            [.. InvoiceWorkflow.AllowedFrom(row.Status, row.DueOn, today, payments.Count > 0).Select(allowed => allowed.ToString())],
            InvoiceRules.CanRecordPayment(row.Status),
            InvoiceRules.CanEditDueDate(row.Status),
            InvoiceRules.IsPastDue(row.Status, balance, row.DueOn, today),
            row.CreatedAt,
            row.UpdatedAt);
    }

    private static bool TryRoute(string site, string invoiceNumber, out Site parsed) =>
        BusinessSites.TryParse(site, out parsed) && InvoiceRules.IsNumber(invoiceNumber);

    private static IResult NotFound(string sentence = NotFoundSentence) =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: sentence);

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail);

    private static IResult DueProblem(string sentence) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["dueOn"] = [sentence] });
}
