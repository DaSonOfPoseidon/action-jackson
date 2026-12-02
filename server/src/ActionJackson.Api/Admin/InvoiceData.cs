using ActionJackson.Core;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// The two questions about invoices that more than one endpoint asks, each answered by one query here: how much of an
// invoice has been paid (the detail, the list and a payment under the invoice's lock), and which invoice of a quote
// is the live one (the quote's detail, a quote move and a conversion).
internal static class InvoiceData
{
    // The sum of each invoice's payments, by invoice id; an invoice with none is absent (paid 0). The only place the
    // paid amount is summed: the balance is Core's InvoiceRules.Balance of the total and this.
    public static async Task<Dictionary<Guid, decimal>> PaidAsync(
        BusinessDbContext db,
        IReadOnlyCollection<Guid> invoiceIds,
        CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return [];
        }

        var ids = invoiceIds.ToList();
        return await db.Payments
            .AsNoTracking()
            .Where(payment => ids.Contains(payment.InvoiceId))
            .GroupBy(payment => payment.InvoiceId)
            .Select(group => new { Id = group.Key, Paid = group.Sum(payment => payment.Amount) })
            .ToDictionaryAsync(row => row.Id, row => row.Paid, cancellationToken);
    }

    public static async Task<decimal> PaidAsync(BusinessDbContext db, Guid invoiceId, CancellationToken cancellationToken) =>
        (await PaidAsync(db, [invoiceId], cancellationToken)).GetValueOrDefault(invoiceId);

    // The number and status of the quote's live invoice (any but Cancelled: the database lets a quote have one), or null.
    public static async Task<(string Number, InvoiceStatus Status)?> LiveInvoiceAsync(
        BusinessDbContext db,
        Guid quoteId,
        CancellationToken cancellationToken)
    {
        InvoiceStatus[] live = [.. InvoiceStatuses.Live];
        var row = await db.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.QuoteId == quoteId && live.Contains(invoice.Status))
            .Select(invoice => new { invoice.InvoiceNumber, invoice.Status })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.InvoiceNumber, row.Status);
    }
}
