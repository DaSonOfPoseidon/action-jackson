using ActionJackson.Core;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

public class ReadSnapshotTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [DbFact]
    public async Task Every_read_sees_the_rows_as_the_first_one_did_though_another_connection_commits_between()
    {
        var first = Rows.Customer();
        var second = Rows.Customer();
        await using (var seed = database.Lan())
        {
            seed.Customers.Add(first);
            await seed.SaveChangesAsync();
        }

        await using var reader = database.Lan();
        var (before, after) = await ReadSnapshot.ExecuteAsync(reader, async ct =>
        {
            var before = await reader.Customers.AsNoTracking().CountAsync(c => c.Id == first.Id || c.Id == second.Id, ct);

            // Another request commits between this one's queries.
            await using (var other = database.Lan())
            {
                other.Customers.Add(second);
                await other.SaveChangesAsync(ct);
            }

            var after = await reader.Customers.AsNoTracking().CountAsync(c => c.Id == first.Id || c.Id == second.Id, ct);
            return (before, after);
        });

        Assert.Equal(1, before);
        Assert.Equal(1, after);

        // Outside the snapshot the new row is there, and the context is usable again.
        Assert.Null(reader.Database.CurrentTransaction);
        Assert.Equal(2, await reader.Customers.AsNoTracking().CountAsync(c => c.Id == first.Id || c.Id == second.Id));
    }

    [DbFact]
    public async Task Without_a_snapshot_the_same_two_reads_disagree()
    {
        // The control for the test above: it fails if the database's default isolation ever makes it pass for no reason.
        var first = Rows.Customer();
        var second = Rows.Customer();
        await using (var seed = database.Lan())
        {
            seed.Customers.Add(first);
            await seed.SaveChangesAsync();
        }

        await using var reader = database.Lan();
        var before = await reader.Customers.AsNoTracking().CountAsync(c => c.Id == first.Id || c.Id == second.Id);
        await using (var other = database.Lan())
        {
            other.Customers.Add(second);
            await other.SaveChangesAsync();
        }

        var after = await reader.Customers.AsNoTracking().CountAsync(c => c.Id == first.Id || c.Id == second.Id);
        Assert.Equal(1, before);
        Assert.Equal(2, after);
    }

    [DbFact]
    public async Task Inside_a_transaction_of_the_caller_it_reads_in_that_transaction_and_leaves_it_open()
    {
        await using var lan = database.Lan();
        await using var outer = await lan.Database.BeginTransactionAsync();

        var inside = await ReadSnapshot.ExecuteAsync(lan, _ => Task.FromResult(lan.Database.CurrentTransaction is not null));

        Assert.True(inside);
        Assert.NotNull(lan.Database.CurrentTransaction);
        await outer.RollbackAsync();
    }

    [DbFact]
    public async Task A_failing_read_rolls_back_and_rethrows()
    {
        await using var lan = database.Lan();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ReadSnapshot.ExecuteAsync<int>(lan, _ => throw new InvalidOperationException("boom")));

        Assert.Null(lan.Database.CurrentTransaction);
    }

    [DbFact]
    public async Task The_core_context_reads_in_a_snapshot_too_though_another_connection_commits_between()
    {
        // The admin's telemetry pages are built from several queries of core tables.
        var mark = $"/snapshot-{Guid.NewGuid():N}";
        var at = new DateTimeOffset(2090, 1, 1, 12, 0, 0, TimeSpan.Zero);

        await using var reader = database.Core();
        var (before, after) = await ReadSnapshot.ExecuteAsync(reader, async ct =>
        {
            var before = await reader.PageViews.AsNoTracking().CountAsync(v => v.Path == mark, ct);
            await using (var other = database.Core())
            {
                other.PageViews.Add(new PageView { Site = Site.Main, Path = mark, DeviceClass = "other", At = at });
                await other.SaveChangesAsync(ct);
            }

            var after = await reader.PageViews.AsNoTracking().CountAsync(v => v.Path == mark, ct);
            return (before, after);
        });

        Assert.Equal(0, before);
        Assert.Equal(0, after);
        Assert.Null(reader.Database.CurrentTransaction);
        Assert.Equal(1, await reader.PageViews.AsNoTracking().CountAsync(v => v.Path == mark));
    }
}
