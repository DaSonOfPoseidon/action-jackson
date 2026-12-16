using ActionJackson.Api.Platform;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Api.Tests.Platform;
using ActionJackson.Api.Telemetry;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ActionJackson.Api.Tests.Telemetry;

// Retention deletes by age across a whole table, so every test marks its own rows (a unique path, fingerprint, address or
// key) and asserts on those only. The tests of a class run one after another, never at the same time.
public class RetentionServiceTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private sealed class Rig : IAsyncDisposable
    {
        private readonly ServiceProvider provider;

        public Rig(string connectionString, Action<TelemetryOptions>? tune = null)
        {
            Connection = connectionString;
            Time = new ManualTime(Now);
            Logs = new LogSink();
            var services = new ServiceCollection();
            // The function is read each time a context is made, so a test can break and then mend the database.
            services.AddActionJacksonData(_ => Connection);
            services.AddLogging(logging => logging.AddProvider(Logs));
            services.AddSingleton<TimeProvider>(Time);
            services.Configure<TelemetryOptions>(options => tune?.Invoke(options));
            provider = services.BuildServiceProvider();
            Service = new RetentionService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                Time,
                provider.GetRequiredService<IOptions<TelemetryOptions>>(),
                provider.GetRequiredService<ILogger<RetentionService>>());
        }

        public string Connection { get; set; }

        public ManualTime Time { get; }

        public LogSink Logs { get; }

        public RetentionService Service { get; }

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    private Rig NewRig(Action<TelemetryOptions>? tune = null) => new(database.ConnectionString, tune);

    private static string Mark() => "t-" + Guid.NewGuid().ToString("N");

    private async Task SeedAsync(Action<CoreDbContext> add)
    {
        await using var db = database.Core();
        add(db);
        await db.SaveChangesAsync();
    }

    // Default retention is 183 days (six months): older than Now - 183 days goes.
    private static readonly DateTimeOffset Cutoff = Now - (183 * Day);

    private static ServerError Server(string mark, DateTimeOffset lastSeen) => new()
    {
        Source = ErrorSource.Api,
        Fingerprint = mark,
        Type = "t",
        Message = "m",
        Stack = "s",
        Path = "/p",
        FirstSeen = lastSeen - Day,
        LastSeen = lastSeen,
    };

    private static ClientError Browser(string mark, DateTimeOffset lastSeen) => new()
    {
        Source = ErrorSource.Browser,
        Site = Site.Lan,
        Fingerprint = mark,
        Type = "t",
        Message = "m",
        Stack = "s",
        Url = "/p",
        FirstSeen = lastSeen - Day,
        LastSeen = lastSeen,
    };

    private static EmailOutboxMessage Email(string mark, EmailStatus status, DateTimeOffset created, DateTimeOffset? sent) => new()
    {
        ToAddress = mark + "@example.com",
        Subject = "s",
        TextBody = "t",
        HtmlBody = "h",
        Template = "x",
        Status = status,
        CreatedAt = created,
        SentAt = sent,
    };

    private static EdgeReceipt Receipt(string mark, DateTimeOffset created) => new()
    {
        IdempotencyKey = mark,
        Site = Site.Lan,
        Endpoint = "POST /x",
        RequestHash = new string('a', 64),
        ResponseStatus = 200,
        CreatedAt = created,
    };

    [DbFact]
    public async Task Views_vitals_and_request_metrics_older_than_the_retention_are_deleted_and_the_boundary_is_kept()
    {
        var mark = Mark();
        await SeedAsync(db =>
        {
            foreach (var site in Enum.GetValues<Site>())
            {
                db.PageViews.Add(new PageView { Site = site, Path = $"/{mark}/old", DeviceClass = "other", At = Cutoff - TimeSpan.FromSeconds(1) });
                db.PageViews.Add(new PageView { Site = site, Path = $"/{mark}/edge", DeviceClass = "other", At = Cutoff });
                db.PageViews.Add(new PageView { Site = site, Path = $"/{mark}/new", DeviceClass = "other", At = Cutoff + TimeSpan.FromSeconds(1) });
                db.WebVitals.Add(new WebVital { Site = site, Path = $"/{mark}/old", Metric = "LCP", Value = 1, At = Cutoff - TimeSpan.FromSeconds(1) });
                db.WebVitals.Add(new WebVital { Site = site, Path = $"/{mark}/edge", Metric = "LCP", Value = 1, At = Cutoff });
                db.WebVitals.Add(new WebVital { Site = site, Path = $"/{mark}/new", Metric = "LCP", Value = 1, At = Cutoff + TimeSpan.FromSeconds(1) });
            }

            db.RequestMetrics.Add(new RequestMetric { Method = "GET", Route = $"/{mark}/old", Status = 200, DurationMs = 1, At = Cutoff - TimeSpan.FromSeconds(1) });
            db.RequestMetrics.Add(new RequestMetric { Method = "GET", Route = $"/{mark}/edge", Status = 200, DurationMs = 1, At = Cutoff });
            db.RequestMetrics.Add(new RequestMetric { Method = "GET", Route = $"/{mark}/new", Status = 200, DurationMs = 1, At = Cutoff + TimeSpan.FromSeconds(1) });
        });
        await using var rig = NewRig();

        var result = await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        Assert.Equal(0, result.Failures);
        Assert.Equal(4, await read.PageViews.CountAsync(v => v.Path == $"/{mark}/edge"));
        Assert.Equal(4, await read.PageViews.CountAsync(v => v.Path == $"/{mark}/new"));
        Assert.Equal(0, await read.PageViews.CountAsync(v => v.Path == $"/{mark}/old"));
        Assert.Equal(4, await read.WebVitals.CountAsync(v => v.Path == $"/{mark}/edge"));
        Assert.Equal(4, await read.WebVitals.CountAsync(v => v.Path == $"/{mark}/new"));
        Assert.Equal(0, await read.WebVitals.CountAsync(v => v.Path == $"/{mark}/old"));
        Assert.Equal(1, await read.RequestMetrics.CountAsync(m => m.Route == $"/{mark}/edge"));
        Assert.Equal(1, await read.RequestMetrics.CountAsync(m => m.Route == $"/{mark}/new"));
        Assert.Equal(0, await read.RequestMetrics.CountAsync(m => m.Route == $"/{mark}/old"));
    }

    [DbFact]
    public async Task Errors_are_judged_by_when_they_were_last_seen_not_first()
    {
        var oldMark = Mark();
        var recentMark = Mark();
        var edgeMark = Mark();
        await SeedAsync(db =>
        {
            db.ServerErrors.Add(Server(oldMark, Cutoff - TimeSpan.FromSeconds(1)));
            db.ServerErrors.Add(Server(edgeMark, Cutoff));
            // Seen first long ago, and again yesterday: kept.
            db.ServerErrors.Add(Recent(Server(recentMark, Now - Day)));
            db.ClientErrors.Add(Browser(oldMark, Cutoff - TimeSpan.FromSeconds(1)));
            db.ClientErrors.Add(Browser(edgeMark, Cutoff));
            db.ClientErrors.Add(Recent(Browser(recentMark, Now - Day)));
        });
        await using var rig = NewRig();

        await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        Assert.False(await read.ServerErrors.AnyAsync(e => e.Fingerprint == oldMark));
        Assert.True(await read.ServerErrors.AnyAsync(e => e.Fingerprint == edgeMark));
        Assert.True(await read.ServerErrors.AnyAsync(e => e.Fingerprint == recentMark));
        Assert.False(await read.ClientErrors.AnyAsync(e => e.Fingerprint == oldMark));
        Assert.True(await read.ClientErrors.AnyAsync(e => e.Fingerprint == edgeMark));
        Assert.True(await read.ClientErrors.AnyAsync(e => e.Fingerprint == recentMark));
    }

    private static T Recent<T>(T error)
        where T : ErrorRecord
    {
        error.FirstSeen = Now - (400 * Day);
        return error;
    }

    [DbFact]
    public async Task A_sent_email_goes_after_30_days_and_a_pending_or_failed_one_never_does()
    {
        var mark = Mark();
        var old = Now - (2000 * Day);
        var sentCutoff = Now - (30 * Day);
        await SeedAsync(db =>
        {
            db.EmailOutbox.Add(Email(mark + "-sent-old", EmailStatus.Sent, old, old));
            db.EmailOutbox.Add(Email(mark + "-sent-before", EmailStatus.Sent, old, sentCutoff - TimeSpan.FromSeconds(1)));
            db.EmailOutbox.Add(Email(mark + "-sent-edge", EmailStatus.Sent, old, sentCutoff));
            db.EmailOutbox.Add(Email(mark + "-sent-recent", EmailStatus.Sent, old, Now - Day));
            db.EmailOutbox.Add(Email(mark + "-sent-nosent", EmailStatus.Sent, old, null));
            db.EmailOutbox.Add(Email(mark + "-pending-2020", EmailStatus.Pending, old, null));
            db.EmailOutbox.Add(Email(mark + "-failed-2020", EmailStatus.Failed, old, null));
        });
        await using var rig = NewRig();

        await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        var left = (await read.EmailOutbox.Where(e => e.ToAddress.StartsWith(mark)).Select(e => e.ToAddress).ToListAsync())
            .Select(address => address[(mark.Length + 1)..^"@example.com".Length])
            .Order()
            .ToArray();
        Assert.Equal(["failed-2020", "pending-2020", "sent-edge", "sent-nosent", "sent-recent"], left);
    }

    [DbFact]
    public async Task A_receipt_is_never_deleted_however_old_it_is()
    {
        // The edge sends a request again for as long as it has no recorded answer, and a run starts 30 seconds after the API does: a receipt
        // deleted after an outage, just before that send, would make a second consultation.
        var mark = Mark();
        await SeedAsync(db =>
        {
            db.EdgeReceipts.Add(Receipt(mark + "-ancient", Now - (3000 * Day)));
            db.EdgeReceipts.Add(Receipt(mark + "-new", Now));
        });
        await using var rig = NewRig(options => options.RetentionDays = TelemetryOptions.MinRetentionDays);

        var result = await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        var keys = await read.EdgeReceipts.Where(r => r.IdempotencyKey.StartsWith(mark)).Select(r => r.IdempotencyKey).OrderBy(k => k).ToListAsync();
        Assert.Equal([mark + "-ancient", mark + "-new"], keys);
        Assert.DoesNotContain("edge_receipts", result.Deleted.Keys);
    }

    [DbFact]
    public async Task A_refused_offline_replay_older_than_the_retention_goes_from_both_sites_and_the_boundary_is_kept()
    {
        var mark = Mark();
        OfflineRefusal Refusal(string suffix, DateTimeOffset at) => new()
        {
            Kind = "booking",
            ReceivedAt = at,
            Status = 409,
            Title = "Conflict",
            Name = mark + suffix,
        };

        await using (var lan = database.Lan())
        {
            lan.OfflineRefusals.AddRange(Refusal("-old", Cutoff - TimeSpan.FromSeconds(1)), Refusal("-edge", Cutoff), Refusal("-new", Cutoff + TimeSpan.FromSeconds(1)));
            await lan.SaveChangesAsync();
        }

        await using (var car = database.Car())
        {
            car.OfflineRefusals.AddRange(Refusal("-old", Cutoff - Day), Refusal("-edge", Cutoff), Refusal("-new", Now));
            await car.SaveChangesAsync();
        }

        await using var rig = NewRig();

        var result = await rig.Service.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, result.Failures);
        Assert.True(result.Deleted["offline_refusals(lan)"] >= 1);
        Assert.True(result.Deleted["offline_refusals(car)"] >= 1);
        await using var readLan = database.Lan();
        await using var readCar = database.Car();
        Assert.Equal(
            [mark + "-edge", mark + "-new"],
            await readLan.OfflineRefusals.Where(r => r.Name!.StartsWith(mark)).Select(r => r.Name!).OrderBy(n => n).ToListAsync());
        Assert.Equal(
            [mark + "-edge", mark + "-new"],
            await readCar.OfflineRefusals.Where(r => r.Name!.StartsWith(mark)).Select(r => r.Name!).OrderBy(n => n).ToListAsync());
    }

    [DbFact]
    public async Task The_retention_days_setting_decides_for_refused_replays_too()
    {
        var mark = Mark();
        await using (var lan = database.Lan())
        {
            lan.OfflineRefusals.AddRange(
                new OfflineRefusal { Kind = "consultation", ReceivedAt = Now - (10 * Day), Status = 400, Title = "t", Name = mark + "-ten" },
                new OfflineRefusal { Kind = "consultation", ReceivedAt = Now - (6 * Day), Status = 400, Title = "t", Name = mark + "-six" });
            await lan.SaveChangesAsync();
        }

        await using var rig = NewRig(options => options.RetentionDays = 7);

        await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Lan();
        Assert.Equal([mark + "-six"], await read.OfflineRefusals.Where(r => r.Name!.StartsWith(mark)).Select(r => r.Name!).ToListAsync());
    }

    [DbFact]
    public async Task The_audit_log_is_never_touched()
    {
        var mark = Mark();
        await SeedAsync(db => db.AuditLog.Add(new AuditLogEntry
        {
            At = Now - (3000 * Day),
            Actor = mark,
            Action = "test",
            EntityType = "test",
            EntityId = "1",
            Ip = "203.0.113.1",
        }));
        await using var rig = NewRig(options =>
        {
            options.RetentionDays = TelemetryOptions.MinRetentionDays;
            options.SentEmailDays = 1;
        });

        await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        Assert.True(await read.AuditLog.AnyAsync(e => e.Actor == mark));
    }

    [DbFact]
    public async Task More_rows_than_one_batch_are_all_deleted_in_several_statements()
    {
        var mark = Mark();
        await SeedAsync(db =>
        {
            for (var i = 0; i < 11; i++)
            {
                db.PageViews.Add(new PageView { Site = Site.Dev, Path = $"/{mark}/{i}", DeviceClass = "other", At = Cutoff - Day });
            }

            db.PageViews.Add(new PageView { Site = Site.Dev, Path = $"/{mark}/keep", DeviceClass = "other", At = Now });
        });
        await using var rig = NewRig(options => options.DeleteBatchSize = 3);

        var result = await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        Assert.Equal(["/" + mark + "/keep"], await read.PageViews.Where(v => v.Path.StartsWith("/" + mark)).Select(v => v.Path).ToListAsync());
        Assert.True(result.Deleted["page_views(dev)"] >= 11);
    }

    [DbFact]
    public async Task A_run_exactly_one_batch_long_stops_without_another_statement_failing()
    {
        var mark = Mark();
        await SeedAsync(db =>
        {
            for (var i = 0; i < 3; i++)
            {
                db.WebVitals.Add(new WebVital { Site = Site.Car, Path = $"/{mark}/{i}", Metric = "CLS", Value = 0, At = Cutoff - Day });
            }
        });
        await using var rig = NewRig(options => options.DeleteBatchSize = 3);

        var result = await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        Assert.Equal(0, await read.WebVitals.CountAsync(v => v.Path.StartsWith("/" + mark)));
        Assert.Equal(0, result.Failures);
    }

    [DbFact]
    public async Task The_clock_decides_so_a_day_later_the_boundary_row_goes()
    {
        var mark = Mark();
        await SeedAsync(db => db.PageViews.Add(new PageView { Site = Site.Main, Path = $"/{mark}", DeviceClass = "other", At = Cutoff }));
        await using var rig = NewRig();

        await rig.Service.RunOnceAsync(CancellationToken.None);
        await using (var read = database.Core())
        {
            Assert.True(await read.PageViews.AnyAsync(v => v.Path == $"/{mark}"));
        }

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var after = database.Core();
        Assert.False(await after.PageViews.AnyAsync(v => v.Path == $"/{mark}"));
    }

    [DbFact]
    public async Task The_retention_days_setting_is_used()
    {
        var mark = Mark();
        await SeedAsync(db =>
        {
            db.PageViews.Add(new PageView { Site = Site.Main, Path = $"/{mark}/10", DeviceClass = "other", At = Now - (10 * Day) });
            db.PageViews.Add(new PageView { Site = Site.Main, Path = $"/{mark}/5", DeviceClass = "other", At = Now - (5 * Day) });
        });
        await using var rig = NewRig(options => options.RetentionDays = 7);

        await rig.Service.RunOnceAsync(CancellationToken.None);

        await using var read = database.Core();
        Assert.Equal(["/" + mark + "/5"], await read.PageViews.Where(v => v.Path.StartsWith("/" + mark)).Select(v => v.Path).ToListAsync());
    }

    [DbFact]
    public async Task An_unreachable_database_is_logged_not_raised_and_the_next_run_deletes()
    {
        var mark = Mark();
        await SeedAsync(db => db.PageViews.Add(new PageView { Site = Site.Lan, Path = $"/{mark}", DeviceClass = "other", At = Cutoff - Day }));
        await using var rig = NewRig();
        var good = rig.Connection;
        rig.Connection = new NpgsqlConnectionStringBuilder(good) { Host = "127.0.0.1", Port = 1, Timeout = 2 }.ConnectionString;

        var failed = await rig.Service.RunOnceAsync(CancellationToken.None);

        Assert.True(failed.Failures > 0);
        Assert.Contains(rig.Logs.Lines, line => line.Level == LogLevel.Error && line.Message.Contains("retention", StringComparison.OrdinalIgnoreCase));
        await using (var read = database.Core())
        {
            Assert.True(await read.PageViews.AnyAsync(v => v.Path == $"/{mark}"));
        }

        rig.Connection = good;
        var mended = await rig.Service.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, mended.Failures);
        await using var after = database.Core();
        Assert.False(await after.PageViews.AnyAsync(v => v.Path == $"/{mark}"));
    }

    [DbFact]
    public async Task A_failure_in_one_table_does_not_stop_the_others()
    {
        var mark = Mark();
        await SeedAsync(db =>
        {
            db.RequestMetrics.Add(new RequestMetric { Method = "GET", Route = $"/{mark}", Status = 200, DurationMs = 1, At = Cutoff - Day });
            db.PageViews.Add(new PageView { Site = Site.Lan, Path = $"/{mark}", DeviceClass = "other", At = Cutoff - Day });
        });
        await using var rig = NewRig();

        // A trigger that refuses every delete from page_views, so that step fails.
        await ExecuteAsync("""
            CREATE OR REPLACE FUNCTION core.refuse_delete() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'refused'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER refuse_page_view_delete BEFORE DELETE ON core.page_views FOR EACH ROW EXECUTE FUNCTION core.refuse_delete();
            """);
        try
        {
            var result = await rig.Service.RunOnceAsync(CancellationToken.None);

            Assert.True(result.Failures > 0);
            await using var read = database.Core();
            Assert.False(await read.RequestMetrics.AnyAsync(m => m.Route == $"/{mark}"));
            Assert.True(await read.PageViews.AnyAsync(v => v.Path == $"/{mark}"));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER IF EXISTS refuse_page_view_delete ON core.page_views; DROP FUNCTION IF EXISTS core.refuse_delete();");
            await using var clean = database.Core();
            await clean.PageViews.Where(v => v.Path == $"/{mark}").ExecuteDeleteAsync();
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await database.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [DbFact]
    public async Task A_cancelled_run_stops_and_is_not_counted_as_a_failure()
    {
        await using var rig = NewRig();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Service.RunOnceAsync(cancelled.Token));
    }

    [DbFact]
    public async Task The_service_runs_once_when_the_host_starts()
    {
        var mark = Mark();
        // Seeded before the host starts, older than the host's clock (2026-11-23) minus 183 days.
        await SeedAsync(db => db.PageViews.Add(new PageView { Site = Site.Lan, Path = $"/{mark}", DeviceClass = "other", At = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        using var host = new FormsHost(database, services => services.Configure<TelemetryOptions>(options => options.RetentionStartDelay = TimeSpan.Zero));

        var service = host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<RetentionService>().Single();
        await service.FirstRun.WaitAsync(TimeSpan.FromSeconds(30));

        await using var read = database.Core();
        Assert.False(await read.PageViews.AnyAsync(v => v.Path == $"/{mark}"));
    }
}
