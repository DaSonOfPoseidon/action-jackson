using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The three invoice classes share one SharedAdminHost, as one xunit collection: a host is a whole application, and
// Api.Tests peaks at about 970 MiB of the 1 GiB the checks run in, so one more host per class would not fit. The
// classes of a collection run one after the other, so a test that moves the clock or reads a counter is alone.
[CollectionDefinition(Name)]
public sealed class InvoiceCollection : ICollectionFixture<SharedAdminHost>
{
    public const string Name = "invoice-admin";
}

// What the invoice test classes share: seeding, the calls and the bodies. Every class is on SharedAdminHost, so one
// application and one database serve all of its tests: a test finds its own rows by a token of its own in the
// customer's name, makes its own session, and never changes what another test reads. The host's clock stands at
// 2026-11-23 12:00 UTC, which is Chicago's 2026-11-23, and only a test that says so moves it (and puts it back).
public abstract class InvoiceTestBase(SharedAdminHost shared)
{
    internal static readonly DateOnly Today = new(2026, 11, 23);
    internal static readonly DateTimeOffset Base = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    internal TestDatabase database => shared.Database;

    internal AdminHost host => shared.Host!;

    internal static string Token() => $"zz{Guid.NewGuid():N}"[..14];

    internal static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string QuotePath(string site, string number) => $"/api/admin/{site}/quotes/{number}";

    internal static string InvoicePath(string site, string number) => $"/api/admin/{site}/invoices/{number}";

    internal async Task<(AdminSession Session, string Email)> SignedIn()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var response = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return (session, user.Email!);
    }

    internal BusinessDbContext Open(Site site) => site == Site.Lan ? database.Lan() : database.Car();

    internal sealed record SeededQuote(Guid Id, Guid CustomerId, string Number, string Name, string Email, DateTimeOffset UpdatedAt);

    // A quote of its own. The lines default to one catalog-less line of 50.00 (a subtotal and total of 50.00); pass
    // `lines` for others, or an empty list for a quote with none (a whole-home quote waiting for its survey).
    internal async Task<SeededQuote> SeedQuote(
        Site site,
        string name,
        QuoteStatus status = QuoteStatus.Approved,
        string kind = QuoteKinds.DropsOnly,
        IReadOnlyList<QuoteLine>? lines = null,
        decimal? subtotal = null,
        decimal? total = null,
        decimal discountPercent = 0m,
        DateTimeOffset? at = null,
        string? email = null,
        string? customerPhone = "(555) 123-4567",
        string? details = null)
    {
        lines ??= [Line("Install", 1m, 50m)];
        await using var db = Open(site);
        var customer = new Customer { Name = name, Email = email ?? $"{Guid.NewGuid():N}@example.com", Phone = customerPhone };
        var sum = lines.Sum(line => line.LineTotal);
        var quote = new Quote
        {
            QuoteNumber = UniqueNumber.RandomEightDigits(),
            CustomerId = customer.Id,
            Status = status,
            Kind = kind,
            DiscountPercent = discountPercent,
            Subtotal = subtotal ?? sum,
            Total = total ?? sum,
            Details = details ?? """{"customer":{"name":"typed"}}""",
            CreatedAt = at ?? Base,
            UpdatedAt = at ?? Base,
        };
        var order = 0;
        foreach (var line in lines)
        {
            line.SortOrder = order++;
            quote.Lines.Add(line);
        }

        db.Customers.Add(customer);
        db.Quotes.Add(quote);
        await db.SaveChangesAsync();
        return new SeededQuote(quote.Id, customer.Id, quote.QuoteNumber, name, customer.Email, quote.UpdatedAt);
    }

    internal static QuoteLine Line(string description, decimal quantity, decimal unitPrice, bool labor = false, decimal? hours = null) => new()
    {
        Description = description,
        Quantity = quantity,
        UnitPrice = unitPrice,
        LineTotal = decimal.Round(quantity * unitPrice, 2),
        IsLabor = labor,
        LaborHours = hours,
    };

    internal sealed record SeededInvoice(
        Guid Id,
        Guid QuoteId,
        Guid CustomerId,
        string Number,
        string QuoteNumber,
        string Name,
        string Email,
        DateTimeOffset UpdatedAt);

    private static int serial;

    // An invoice of its own (with its quote and customer), made straight in the database. The amounts are the
    // invoice's own: payments are added with `payments`. Nothing here goes through the API.
    internal async Task<SeededInvoice> SeedInvoice(
        Site site,
        string name,
        InvoiceStatus status = InvoiceStatus.Sent,
        decimal total = 100m,
        DateOnly? issuedOn = null,
        DateOnly? dueOn = null,
        string? notes = null,
        DateTimeOffset? at = null,
        string? email = null,
        string? customerPhone = "(555) 123-4567",
        IReadOnlyList<(decimal Amount, DateOnly PaidOn, PaymentMethod Method, string? Reference, string? Note)>? payments = null,
        string? number = null,
        string quoteDetails = """{"customer":{"name":"typed"}}""")
    {
        await using var db = Open(site);
        var customer = new Customer { Name = name, Email = email ?? $"{Guid.NewGuid():N}@example.com", Phone = customerPhone };
        var quote = new Quote
        {
            QuoteNumber = UniqueNumber.RandomEightDigits(),
            CustomerId = customer.Id,
            Status = QuoteStatus.Approved,
            Kind = QuoteKinds.DropsOnly,
            Subtotal = total,
            Total = total,
            Details = quoteDetails,
            CreatedAt = Base,
            UpdatedAt = Base,
        };
        var invoice = new Invoice
        {
            InvoiceNumber = number ?? $"INV-2026-{900000 + Interlocked.Increment(ref serial)}",
            QuoteId = quote.Id,
            CustomerId = customer.Id,
            Status = status,
            IssuedOn = issuedOn ?? (status == InvoiceStatus.Draft ? null : Today.AddDays(-10)),
            DueOn = dueOn,
            Subtotal = total,
            Discount = 0m,
            Total = total,
            Notes = notes,
            CreatedAt = at ?? Base,
            UpdatedAt = at ?? Base,
        };
        invoice.Lines.Add(new InvoiceLine { Description = "Install", Quantity = 1m, UnitPrice = total, LineTotal = total });
        db.Customers.Add(customer);
        db.Quotes.Add(quote);
        db.Invoices.Add(invoice);
        foreach (var payment in payments ?? [])
        {
            db.Payments.Add(new Payment
            {
                InvoiceId = invoice.Id,
                Amount = payment.Amount,
                PaidOn = payment.PaidOn,
                Method = payment.Method,
                Reference = payment.Reference,
                Note = payment.Note,
                CreatedAt = (at ?? Base).AddMinutes(1),
            });
        }

        await db.SaveChangesAsync();
        return new SeededInvoice(invoice.Id, quote.Id, customer.Id, invoice.InvoiceNumber, quote.QuoteNumber, name, customer.Email, invoice.UpdatedAt);
    }

    internal static (decimal, DateOnly, PaymentMethod, string?, string?) Paid(decimal amount, DateOnly? on = null) =>
        (amount, on ?? Today.AddDays(-1), PaymentMethod.Check, null, null);

    internal static async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.Equal(status, response.StatusCode);
        return await AdminSession.Json(response);
    }

    internal static async Task<string> DetailOf(HttpResponseMessage response, HttpStatusCode status)
    {
        var problem = await FormsHost.AssertProblem(response, status);
        return problem.GetProperty("detail").GetString()!;
    }

    // The messages of a 400's `errors` member under one key.
    internal static async Task<string[]> ErrorsOf(HttpResponseMessage response, string key)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await AdminSession.Json(response);
        return [.. body.GetProperty("errors").GetProperty(key).EnumerateArray().Select(message => message.GetString()!)];
    }

    internal static async Task<string[]> ErrorKeys(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await AdminSession.Json(response);
        return [.. body.GetProperty("errors").EnumerateObject().Select(property => property.Name)];
    }

    internal static decimal Dec(JsonElement element, string name) => element.GetProperty(name).GetDecimal();

    // ---- the calls ----

    internal static Task<HttpResponseMessage> Convert(AdminSession session, string site, string quoteNumber, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Post, $"{QuotePath(site, quoteNumber)}/invoice", body, withToken);

    internal static Task<HttpResponseMessage> PatchInvoice(AdminSession session, string site, string number, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Patch, InvoicePath(site, number), body, withToken);

    internal static Task<HttpResponseMessage> Pay(AdminSession session, string site, string number, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Post, $"{InvoicePath(site, number)}/payments", body, withToken);

    internal static Task<HttpResponseMessage> Unpay(AdminSession session, string site, string number, string paymentId, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Delete, $"{InvoicePath(site, number)}/payments/{paymentId}", body, withToken);

    internal static async Task<JsonElement> GetInvoice(AdminSession session, string site, string number)
    {
        using var response = await session.Get(InvoicePath(site, number));
        return await Ok(response);
    }

    internal static async Task<JsonElement> GetQuote(AdminSession session, string site, string number)
    {
        using var response = await session.Get(QuotePath(site, number));
        return await Ok(response);
    }

    // ---- the bodies ----

    internal static JsonObject ConvertBody(string status, DateTimeOffset version) => new()
    {
        ["expectedStatus"] = status,
        ["expectedUpdatedAt"] = version.ToString("O"),
    };

    internal static JsonObject Edit(string expected, DateTimeOffset version, string? status = null, string? dueOn = null, string? notes = null)
    {
        var body = new JsonObject
        {
            ["expectedStatus"] = expected,
            ["expectedUpdatedAt"] = version.ToString("O"),
        };
        if (status is not null)
        {
            body["status"] = status;
        }

        if (dueOn is not null)
        {
            body["dueOn"] = dueOn;
        }

        if (notes is not null)
        {
            body["notes"] = notes;
        }

        return body;
    }

    internal static JsonObject Payment(
        DateTimeOffset version,
        decimal amount,
        string? paidOn = null,
        string method = "Check",
        string? reference = null,
        string? note = null)
    {
        var body = new JsonObject
        {
            ["expectedUpdatedAt"] = version.ToString("O"),
            ["amount"] = amount,
            ["paidOn"] = paidOn ?? Date(Today),
            ["method"] = method,
        };
        if (reference is not null)
        {
            body["reference"] = reference;
        }

        if (note is not null)
        {
            body["note"] = note;
        }

        return body;
    }

    internal static JsonObject Version(DateTimeOffset version) => new() { ["expectedUpdatedAt"] = version.ToString("O") };

    // ---- what the database holds ----

    internal async Task<(InvoiceStatus Status, DateTimeOffset UpdatedAt, DateOnly? IssuedOn, DateOnly? DueOn, string? Notes)> StoredInvoice(Site site, Guid id)
    {
        await using var db = Open(site);
        var row = await db.Invoices.AsNoTracking().SingleAsync(invoice => invoice.Id == id);
        return (row.Status, row.UpdatedAt, row.IssuedOn, row.DueOn, row.Notes);
    }

    internal async Task<List<Payment>> StoredPayments(Site site, Guid invoiceId)
    {
        await using var db = Open(site);
        return await db.Payments.AsNoTracking().Where(payment => payment.InvoiceId == invoiceId).OrderBy(payment => payment.CreatedAt).ToListAsync();
    }

    internal async Task<List<AuditLogEntry>> AuditFor(string number, string entityType = "invoice")
    {
        await using var core = database.Core();
        return await core.AuditLog.Where(row => row.EntityType == entityType && row.EntityId == number).OrderBy(row => row.Id).ToListAsync();
    }

    internal async Task<int> NextCounter(Site site, int year)
    {
        await using var core = database.Core();
        return await core.NumberCounters
            .AsNoTracking()
            .Where(row => row.Site == site && row.Kind == NumberAllocator.InvoiceKind && row.Year == year)
            .Select(row => row.NextValue)
            .SingleOrDefaultAsync();
    }
}
