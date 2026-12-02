using ActionJackson.Core;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

public class ClientErrorStoreTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static ClientError Error(string fingerprint, DateTimeOffset seen, string message = "m", string stack = "s", string url = "/p", string? userAgent = null) => new()
    {
        Source = ErrorSource.Browser,
        Site = Site.Lan,
        Fingerprint = fingerprint,
        Type = "TypeError",
        Message = message,
        Stack = stack,
        Url = url,
        UserAgent = userAgent,
        FirstSeen = seen,
        LastSeen = seen,
    };

    private async Task<ClientError> LoadAsync(string fingerprint)
    {
        await using var db = database.Core();
        return await db.ClientErrors.AsNoTracking().SingleAsync(e => e.Fingerprint == fingerprint);
    }

    [DbFact]
    public async Task The_first_upsert_inserts_a_row_with_count_one()
    {
        var fingerprint = Guid.NewGuid().ToString("N");
        await using (var db = database.Core())
        {
            await ClientErrorStore.UpsertAsync(db, Error(fingerprint, T0, userAgent: "ua"), CancellationToken.None);
        }

        var row = await LoadAsync(fingerprint);
        Assert.Equal(1, row.Count);
        Assert.Equal(ErrorSource.Browser, row.Source);
        Assert.Equal(Site.Lan, row.Site);
        Assert.Equal("ua", row.UserAgent);
        Assert.Equal(T0, row.FirstSeen);
        Assert.Equal(T0, row.LastSeen);
    }

    [DbFact]
    public async Task A_repeat_counts_again_keeps_the_first_seen_and_stores_the_latest_sample()
    {
        var fingerprint = Guid.NewGuid().ToString("N");
        await using (var db = database.Core())
        {
            await ClientErrorStore.UpsertAsync(db, Error(fingerprint, T0, "first", "s1", "/a", "ua1"), CancellationToken.None);
            await ClientErrorStore.UpsertAsync(db, Error(fingerprint, T0.AddMinutes(5), "second", "s2", "/b", "ua2"), CancellationToken.None);
        }

        var row = await LoadAsync(fingerprint);
        Assert.Equal(2, row.Count);
        Assert.Equal("second", row.Message);
        Assert.Equal("s2", row.Stack);
        Assert.Equal("/b", row.Url);
        Assert.Equal("ua2", row.UserAgent);
        Assert.Equal(T0, row.FirstSeen);
        Assert.Equal(T0.AddMinutes(5), row.LastSeen);
    }

    [DbFact]
    public async Task An_older_report_never_moves_last_seen_back()
    {
        var fingerprint = Guid.NewGuid().ToString("N");
        await using (var db = database.Core())
        {
            await ClientErrorStore.UpsertAsync(db, Error(fingerprint, T0.AddHours(1)), CancellationToken.None);
            await ClientErrorStore.UpsertAsync(db, Error(fingerprint, T0), CancellationToken.None);
        }

        Assert.Equal(T0.AddHours(1), (await LoadAsync(fingerprint)).LastSeen);
    }

    [DbFact]
    public async Task Long_text_is_cut_to_its_limits_and_a_nul_is_dropped()
    {
        var fingerprint = Guid.NewGuid().ToString("N");
        await using (var db = database.Core())
        {
            await ClientErrorStore.UpsertAsync(
                db,
                Error(fingerprint, T0, new string('m', 5000) + "\0", new string('s', 40000), "/" + new string('u', 5000), new string('a', 900)),
                CancellationToken.None);
        }

        var row = await LoadAsync(fingerprint);
        Assert.Equal(ClientErrorStore.MaxMessage, row.Message.Length);
        Assert.Equal(ClientErrorStore.MaxStack, row.Stack.Length);
        Assert.Equal(ClientErrorStore.MaxUrl, row.Url.Length);
        Assert.Equal(ClientErrorStore.MaxUserAgent, row.UserAgent!.Length);
    }

    [DbFact]
    public async Task The_same_fingerprint_from_another_source_is_another_row()
    {
        var fingerprint = Guid.NewGuid().ToString("N");
        await using (var db = database.Core())
        {
            await ClientErrorStore.UpsertAsync(db, Error(fingerprint, T0), CancellationToken.None);
            var edge = Error(fingerprint, T0);
            edge.Source = ErrorSource.Edge;
            await ClientErrorStore.UpsertAsync(db, edge, CancellationToken.None);
        }

        await using var read = database.Core();
        Assert.Equal(2, await read.ClientErrors.CountAsync(e => e.Fingerprint == fingerprint));
    }

    [DbFact]
    public async Task Concurrent_reports_lose_no_count()
    {
        var fingerprint = Guid.NewGuid().ToString("N");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var db = database.Core();
            await ClientErrorStore.UpsertAsync(db, Error(fingerprint, T0), CancellationToken.None);
        }));

        Assert.Equal(12, (await LoadAsync(fingerprint)).Count);
    }
}
