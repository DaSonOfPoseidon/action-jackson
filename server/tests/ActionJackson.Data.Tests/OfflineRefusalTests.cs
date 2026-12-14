using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

// offline_refusals: the public writes the edge queued while the API was down and the API then refused (a 4xx), kept so an admin
// can answer the customer. One table in each business schema.
public class OfflineRefusalTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private static OfflineRefusal Refusal(string? key = null, string kind = "booking", int status = 409) => new()
    {
        Kind = kind,
        ReceivedAt = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero),
        RefusedAt = new DateTimeOffset(2026, 12, 14, 12, 30, 0, TimeSpan.Zero),
        Status = status,
        Title = "Conflict",
        Detail = "That time isn't available.",
        Errors = """{"time":["That time isn't available."]}""",
        Name = "Jane",
        Email = "jane@example.com",
        Phone = "555",
        Body = """{"quoteNumber":"12345678"}""",
        IdempotencyKey = key,
    };

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task Each_business_schema_has_the_table_with_jsonb_errors_and_body_and_an_index_on_received_at(string schema)
    {
        var types = await Rows.ScalarAsync<string>(
            database,
            $"SELECT string_agg(column_name || ':' || data_type || ':' || is_nullable, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = '{schema}' AND table_name = 'offline_refusals'");
        var indexes = await Rows.ScalarAsync<string>(
            database,
            $"SELECT string_agg(indexname, ',' ORDER BY indexname) FROM pg_indexes WHERE schemaname = '{schema}' AND tablename = 'offline_refusals'");

        Assert.Contains("body:jsonb:YES", types);
        Assert.Contains("errors:jsonb:NO", types);
        Assert.Contains("idempotency_key:character varying:YES", types);
        Assert.Contains("received_at:timestamp with time zone:NO", types);
        Assert.Contains("status:integer:NO", types);
        Assert.Contains("ix_offline_refusals_received_at", indexes);
        Assert.Contains("ix_offline_refusals_idempotency_key", indexes);
    }

    [DbFact]
    public async Task A_refusal_round_trips_in_the_site_it_was_written_to_only()
    {
        var refusal = Refusal(Guid.NewGuid().ToString("D"));
        await using (var lan = database.Lan())
        {
            lan.OfflineRefusals.Add(refusal);
            await lan.SaveChangesAsync();
        }

        await using var read = database.Lan();
        var stored = await read.OfflineRefusals.SingleAsync(r => r.Id == refusal.Id);
        Assert.Equal("booking", stored.Kind);
        Assert.Equal(409, stored.Status);
        Assert.Equal(refusal.ReceivedAt, stored.ReceivedAt);
        Assert.Contains("12345678", stored.Body);
        Assert.Contains("isn't available", stored.Errors);
        await using var car = database.Car();
        Assert.False(await car.OfflineRefusals.AnyAsync(r => r.Id == refusal.Id));
    }

    [DbFact]
    public async Task One_key_is_one_refusal_and_refusals_without_a_key_are_not_limited()
    {
        var key = Guid.NewGuid().ToString("D");
        await using (var db = database.Car())
        {
            db.OfflineRefusals.AddRange(Refusal(), Refusal(), Refusal(key));
            await db.SaveChangesAsync();
        }

        await using var again = database.Car();
        again.OfflineRefusals.Add(Refusal(key));
        var failure = await Rows.SaveFailureAsync(again);

        Assert.Equal("23505", failure?.SqlState);
        Assert.Equal("ix_offline_refusals_idempotency_key", failure?.ConstraintName);
    }

    [DbTheory]
    [InlineData("quote")]
    [InlineData("Booking")]
    [InlineData("")]
    public async Task The_kind_is_consultation_or_booking(string kind)
    {
        await using var db = database.Lan();
        db.OfflineRefusals.Add(Refusal(kind: kind));

        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal("23514", failure?.SqlState);
        Assert.Equal("ck_offline_refusals_kind", failure?.ConstraintName);
    }

    [DbTheory]
    [InlineData(399)]
    [InlineData(500)]
    [InlineData(200)]
    public async Task The_status_is_a_4xx(int status)
    {
        await using var db = database.Lan();
        db.OfflineRefusals.Add(Refusal(status: status));

        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal("23514", failure?.SqlState);
        Assert.Equal("ck_offline_refusals_status", failure?.ConstraintName);
    }

    [DbFact]
    public async Task The_errors_are_a_json_object()
    {
        await using var db = database.Lan();
        var refusal = Refusal();
        refusal.Errors = "[]";
        db.OfflineRefusals.Add(refusal);

        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal("23514", failure?.SqlState);
        Assert.Equal("ck_offline_refusals_errors", failure?.ConstraintName);
    }

    [DbFact]
    public async Task A_400_and_a_499_are_kept_and_the_body_may_be_missing()
    {
        await using var db = database.Lan();
        var first = Refusal(status: 400);
        first.Body = null;
        db.OfflineRefusals.AddRange(first, Refusal(status: 499));

        Assert.Null(await Rows.SaveFailureAsync(db));
    }
}
