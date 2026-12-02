using System.Net;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Email;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Tests.Admin;

// The admin's read of the host's status: the database, the email outbox's depth and whether SMTP is set. The reads are
// tested on a database of their own (the outbox has to be empty or known), and the route on the shared admin host.
public class HostStatusAdminTests(TestDatabase database) : IClassFixture<TestDatabase>, IAsyncLifetime
{
    private static readonly DateTimeOffset Oldest = new(1999, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        if (!TestDatabase.CanSkip)
        {
            await using var core = database.Core();
            await core.Database.ExecuteSqlRawAsync("TRUNCATE core.email_outbox");
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static EmailOutboxMessage Email(EmailStatus status, DateTimeOffset createdAt) =>
        new()
        {
            ToAddress = "someone@example.com",
            Subject = "s",
            TextBody = "t",
            HtmlBody = "<p>t</p>",
            Template = "test",
            Status = status,
            CreatedAt = createdAt,
            SentAt = status == EmailStatus.Sent ? createdAt : null,
        };

    private static HostStatusAdmin Admin(CoreDbContext core, string? smtpHost = null, TimeProvider? clock = null) =>
        new(core, Options.Create(new SmtpOptions { Host = smtpHost }), clock ?? TimeProvider.System);

    [DbFact]
    public async Task An_empty_outbox_is_zero_zero_and_no_oldest()
    {
        await using var core = database.Core();

        var status = await Admin(core).ReadAsync(default);

        Assert.Equal("ok", status.Db);
        Assert.Equal(0, status.Outbox!.Pending);
        Assert.Equal(0, status.Outbox.Failed);
        Assert.Null(status.Outbox.OldestPendingAt);
    }

    [DbFact]
    public async Task Pending_and_failed_are_counted_apart_and_a_sent_row_is_neither()
    {
        await using (var seed = database.Core())
        {
            seed.EmailOutbox.AddRange(
                Email(EmailStatus.Pending, Oldest.AddDays(5)),
                Email(EmailStatus.Pending, Oldest),
                Email(EmailStatus.Failed, Oldest.AddYears(-1)),
                Email(EmailStatus.Failed, Oldest.AddYears(-2)),
                Email(EmailStatus.Failed, Oldest.AddYears(-3)),
                Email(EmailStatus.Sent, Oldest.AddYears(-4)));
            await seed.SaveChangesAsync();
        }

        await using var core = database.Core();
        var status = await Admin(core).ReadAsync(default);

        Assert.Equal(2, status.Outbox!.Pending);
        Assert.Equal(3, status.Outbox.Failed);
        // The oldest pending: a Failed or Sent row, however old, never counts.
        Assert.Equal(Oldest, status.Outbox.OldestPendingAt);
    }

    [DbTheory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("smtp.example.com", true)]
    public async Task Smtp_is_configured_exactly_when_the_sender_would_run(string? smtpHost, bool expected)
    {
        await using var core = database.Core();

        var status = await Admin(core, smtpHost).ReadAsync(default);

        Assert.Equal(expected, status.SmtpConfigured);
    }

    [DbFact]
    public async Task The_server_time_is_the_apps_clock()
    {
        await using var core = database.Core();
        var now = new DateTimeOffset(2030, 5, 6, 7, 8, 9, TimeSpan.Zero);

        var status = await Admin(core, clock: new FixedTime(now)).ReadAsync(default);

        Assert.Equal(now, status.ServerTime);
    }

    [DbFact]
    public async Task A_database_that_does_not_answer_is_down_with_no_outbox_never_an_exception()
    {
        var builder = new DbContextOptionsBuilder<CoreDbContext>();
        DataServiceCollectionExtensions.Configure(builder, "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=2", "core");
        await using var core = new CoreDbContext(builder.Options);

        var status = await Admin(core).ReadAsync(default);

        Assert.Equal("down", status.Db);
        Assert.Null(status.Outbox);
    }

    [DbFact]
    public async Task A_cancelled_request_is_not_reported_as_a_database_that_is_down()
    {
        await using var core = database.Core();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Admin(core).ReadAsync(cancelled.Token));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

[Collection(CatalogCollection.Name)]
public class HostStatusRouteTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    private const string Status = "/api/admin/status";

    [DbFact]
    public async Task Signed_out_the_status_is_a_401()
    {
        using var response = await host.NewSession().Get(Status);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [DbFact]
    public async Task A_plain_admin_reads_the_status_and_it_is_never_cached()
    {
        var session = await SignedIn(AdminRoles.Admin);

        using var response = await session.Get(Status);
        var answer = await Ok(response);

        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal("ok", answer.GetProperty("db").GetString());
        Assert.True(answer.GetProperty("outbox").GetProperty("pending").GetInt32() >= 0);
        Assert.True(answer.GetProperty("outbox").GetProperty("failed").GetInt32() >= 0);
        Assert.False(answer.GetProperty("smtpConfigured").GetBoolean());
        Assert.Equal(host.Time.GetUtcNow(), answer.GetProperty("serverTime").GetDateTimeOffset());
    }

    [DbFact]
    public async Task With_the_database_gone_after_sign_in_the_call_is_a_500_from_the_sign_in_check_never_a_db_down_answer()
    {
        var session = await SignedIn(AdminRoles.Admin);
        var configuration = host.Forms.Services.GetRequiredService<IConfiguration>();
        var real = configuration["ConnectionStrings:Postgres"];
        host.TimePasses();
        try
        {
            // Nothing listens on port 1. The cookie's security stamp is read from the database on every request, before the
            // handler can run, so the handler's own "down" answer is not what an admin gets in an outage: a 5xx problem is.
            configuration["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=1";

            using var response = await session.Get(Status);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.DoesNotContain("\"db\"", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            configuration["ConnectionStrings:Postgres"] = real;
        }
    }
}
