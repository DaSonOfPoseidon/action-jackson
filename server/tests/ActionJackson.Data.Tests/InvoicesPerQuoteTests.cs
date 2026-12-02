using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Sql;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

// One live invoice per quote: the unique index on quote_id ignores a cancelled invoice, so a quote can be
// invoiced again once its invoice is cancelled. The migration is the same in both business schemas.
public class InvoicesPerQuoteTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private const string Unique = "23505";
    private const string Check = "23514";

    private static string Number() => $"INV-2030-{Random.Shared.Next(1, 999999):D6}";

    [DbFact]
    public async Task A_cancelled_invoice_frees_its_quote_for_one_live_invoice()
    {
        await using var db = database.Lan();
        var customer = Rows.Customer();
        var quote = Rows.Quote(customer.Id);
        db.Customers.Add(customer);
        db.Quotes.Add(quote);
        var cancelled = Rows.Invoice(quote.Id, customer.Id, Number());
        cancelled.Status = InvoiceStatus.Cancelled;
        var cancelledToo = Rows.Invoice(quote.Id, customer.Id, Number());
        cancelledToo.Status = InvoiceStatus.Cancelled;
        db.Invoices.AddRange(cancelled, cancelledToo, Rows.Invoice(quote.Id, customer.Id, Number()));
        await db.SaveChangesAsync();

        db.Invoices.Add(Rows.Invoice(quote.Id, customer.Id, Number()));
        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal(Unique, failure?.SqlState);
        Assert.Equal("ix_invoices_quote_id", failure?.ConstraintName);
    }

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task Every_live_status_is_refused_a_second_invoice_and_cancelled_is_not(string schema)
    {
        foreach (var status in Enum.GetValues<InvoiceStatus>())
        {
            await using BusinessDbContext db = schema == "lan" ? database.Lan() : database.Car();
            var customer = Rows.Customer();
            var quote = Rows.Quote(customer.Id);
            db.Customers.Add(customer);
            db.Quotes.Add(quote);
            var first = Rows.Invoice(quote.Id, customer.Id, Number());
            first.Status = status;
            db.Invoices.Add(first);
            await db.SaveChangesAsync();

            db.Invoices.Add(Rows.Invoice(quote.Id, customer.Id, Number()));
            var failure = await Rows.SaveFailureAsync(db);

            if (InvoiceStatuses.IsLive(status))
            {
                Assert.Equal(Unique, failure?.SqlState);
            }
            else
            {
                Assert.Null(failure);
            }
        }
    }

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task The_index_filter_is_the_one_the_model_and_the_sql_helper_build(string schema)
    {
        var definition = await Rows.ScalarAsync<string>(
            database,
            $"SELECT indexdef FROM pg_indexes WHERE schemaname = '{schema}' AND indexname = 'ix_invoices_quote_id'");

        await using var lan = database.Lan();
        var modelFilter = lan.Model.FindEntityType(typeof(Invoice))!
            .GetIndexes()
            .Single(index => index.GetDatabaseName() == "ix_invoices_quote_id")
            .GetFilter();

        Assert.Contains("UNIQUE", definition, StringComparison.Ordinal);
        Assert.Equal(BusinessSchemaSql.LiveInvoiceCondition(), modelFilter);
        Assert.Equal("status <> 'Cancelled'", modelFilter);
        Assert.Contains("'Cancelled'", definition, StringComparison.Ordinal);
        Assert.Contains("<>", definition, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task A_discount_over_100_is_refused_and_100_is_kept()
    {
        await using var db = database.Lan();
        var customer = Rows.Customer();
        var first = Rows.Quote(customer.Id);
        var second = Rows.Quote(customer.Id);
        db.Customers.Add(customer);
        db.Quotes.AddRange(first, second);
        var allowed = Rows.Invoice(first.Id, customer.Id, Number());
        allowed.Discount = 100m;
        db.Invoices.Add(allowed);
        await db.SaveChangesAsync();

        var refused = Rows.Invoice(second.Id, customer.Id, Number());
        refused.Discount = 100.01m;
        db.Invoices.Add(refused);
        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal(Check, failure?.SqlState);
        Assert.Equal("ck_invoices_discount", failure?.ConstraintName);
    }

    [DbFact]
    public async Task Notes_of_4000_characters_are_kept_and_4001_are_refused()
    {
        await using var db = database.Car();
        var customer = Rows.Customer();
        var first = Rows.Quote(customer.Id);
        var second = Rows.Quote(customer.Id);
        db.Customers.Add(customer);
        db.Quotes.AddRange(first, second);
        var allowed = Rows.Invoice(first.Id, customer.Id, Number());
        allowed.Notes = new string('n', 4000);
        db.Invoices.Add(allowed);
        await db.SaveChangesAsync();

        var refused = Rows.Invoice(second.Id, customer.Id, Number());
        refused.Notes = new string('n', 4001);
        db.Invoices.Add(refused);
        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal(Check, failure?.SqlState);
        Assert.Equal("ck_invoices_notes", failure?.ConstraintName);
    }

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task Both_schemas_have_the_two_new_checks(string schema)
    {
        var names = await Rows.ScalarAsync<string>(
            database,
            $"""
            SELECT string_agg(c.conname, ',' ORDER BY c.conname) FROM pg_constraint c
            JOIN pg_namespace n ON n.oid = c.connamespace
            WHERE n.nspname = '{schema}' AND c.conname IN ('ck_invoices_discount', 'ck_invoices_notes')
            """);

        Assert.Equal("ck_invoices_discount,ck_invoices_notes", names);
    }
}
