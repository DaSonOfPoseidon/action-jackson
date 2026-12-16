using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using ActionJackson.Api.Platform;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ActionJackson.Api.Tests.Platform;

public class ErrorFingerprintTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception Thrown(string message)
    {
        try
        {
            throw new InvalidOperationException(message);
        }
        catch (Exception e)
        {
            return e;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception OtherThrower()
    {
        try
        {
            throw new InvalidOperationException("x");
        }
        catch (Exception e)
        {
            return e;
        }
    }

    [Fact]
    public void The_message_is_not_part_of_the_fingerprint()
    {
        Assert.Equal(
            ErrorFingerprint.Of(Thrown("user 1 not found"), "/u/{id}"),
            ErrorFingerprint.Of(Thrown("user 2 not found"), "/u/{id}"));
    }

    [Fact]
    public void The_fingerprint_is_64_lowercase_hex_characters()
    {
        var fingerprint = ErrorFingerprint.Of(Thrown("m"), "/r");

        Assert.Matches("^[0-9a-f]{64}$", fingerprint);
    }

    [Fact]
    public void Another_route_is_another_group()
    {
        Assert.NotEqual(ErrorFingerprint.Of(Thrown("m"), "/a"), ErrorFingerprint.Of(Thrown("m"), "/b"));
    }

    [Fact]
    public void Another_throwing_method_is_another_group()
    {
        Assert.NotEqual(ErrorFingerprint.Of(Thrown("m"), "/a"), ErrorFingerprint.Of(OtherThrower(), "/a"));
    }

    [Fact]
    public void The_innermost_exception_type_counts()
    {
        var a = new AggregateException(new InvalidOperationException("a"));
        var b = new AggregateException(new ArgumentException("b"));

        Assert.NotEqual(ErrorFingerprint.Of(a, "/r"), ErrorFingerprint.Of(b, "/r"));
    }

    [Fact]
    public void An_exception_that_was_never_thrown_still_has_a_fingerprint()
    {
        Assert.Matches("^[0-9a-f]{64}$", ErrorFingerprint.Of(new InvalidOperationException("never thrown"), ErrorFingerprint.Unmatched));
    }
}

public class ServerErrorRecorderTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Fail(string message) => throw new InvalidOperationException(message);

    private static void Map(WebApplication app)
    {
        app.MapGet("/fail/{message}", (string message) =>
        {
            Fail(message);
            return "unreachable";
        });
        app.MapGet("/fail-b/{message}", (string message) =>
        {
            Fail(message);
            return "unreachable";
        });
        app.MapGet("/api/{site}/site-fail", (string site) =>
        {
            Fail("site " + site);
            return "unreachable";
        });
        app.MapGet("/api/{site}/odd-fail", (string site) =>
        {
            Fail("odd " + site);
            return "unreachable";
        });
        app.MapGet("/api/{site}/odder-fail", (string site) =>
        {
            Fail("odder " + site);
            return "unreachable";
        });
        app.MapGet("/api/car/literal-fail", () =>
        {
            Fail("literal site");
            return "unreachable";
        });
        app.MapGet("/api/admin/{site}/admin-fail", (string site) =>
        {
            Fail("admin " + site);
            return "unreachable";
        });
        app.MapGet("/long", () =>
        {
            Fail(new string('x', 20_000));
            return "unreachable";
        });
        app.MapGet("/query", () =>
        {
            Fail("with a query");
            return "unreachable";
        });
    }

    // The limit of a recorder in these tests that is meant to finish its write. The production limit (2 s) is the recorder's own
    // behaviour and is tested on its own, below: elsewhere a busy machine (a cold data model, a first connection, a slow disk) must
    // not turn a slow write into a missing row (issues #65 and #132), so a miss here is a real failure.
    private static readonly TimeSpan LongLimit = TimeSpan.FromSeconds(60);

    // A host on the test database records with LongLimit: its one recorder is replaced by one that has it, so an error is
    // still recorded once. A host on another connection string (a database that is down) keeps the production recorder and its
    // 2 second limit, since what it shows is that a 500 is still answered in time.
    private async Task<PlatformHost> StartAsync(string? connectionString = null)
    {
        return await PlatformHost.StartAsync(
            PlatformHost.NewKey(),
            Map,
            builder =>
            {
                builder.Services.AddActionJacksonData(connectionString ?? database.ConnectionString);
                if (connectionString is null)
                {
                    UseLongLimit(builder.Services);
                }
            });
    }

    // Removes exactly the platform's registration of the recorder (AddExceptionHandler adds one entry per handler type) and
    // adds the same recorder, built from the host's own services, with LongLimit.
    private static void UseLongLimit(IServiceCollection services)
    {
        var registered = services.Single(d => d.ServiceType == typeof(IExceptionHandler) && d.ImplementationType == typeof(ServerErrorRecorder));
        services.Remove(registered);
        services.AddSingleton<IExceptionHandler>(provider => new ServerErrorRecorder(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<ILogger<ServerErrorRecorder>>())
        {
            Limit = LongLimit,
        });
    }

    private async Task<List<ActionJackson.Data.Entities.ServerError>> RowsAsync(string pathPrefix)
    {
        await using var db = database.Core();
        return await db.ServerErrors.AsNoTracking().Where(e => e.Path.StartsWith(pathPrefix)).ToListAsync();
    }

    [DbFact]
    public async Task The_same_fault_with_different_messages_is_one_row_with_count_2()
    {
        await using var host = await StartAsync();

        using var first = await host.Client.GetAsync("/fail/same-a");
        using var second = await host.Client.GetAsync("/fail/same-b");

        Assert.Equal(HttpStatusCode.InternalServerError, first.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, second.StatusCode);
        var rows = (await RowsAsync("/fail/same-")).ToList();
        // Path is the latest sample of a group, so the group is found by what it shares.
        var group = Assert.Single(rows);
        Assert.Equal(2, group.Count);
        Assert.Equal("System.InvalidOperationException", group.Type);
        Assert.Equal(ErrorSource.Api, group.Source);
        Assert.Null(group.Site);
        Assert.Matches("^[0-9a-f]{64}$", group.Fingerprint);
        Assert.Equal("same-b", group.Message);
    }

    [DbFact]
    public async Task The_site_is_the_routes_site_when_it_is_one_of_the_four()
    {
        await using var host = await StartAsync();

        using var one = await host.Client.GetAsync("/api/dev/site-fail");
        using var two = await host.Client.GetAsync("/api/car/literal-fail");
        using var three = await host.Client.GetAsync("/api/admin/lan/admin-fail");

        Assert.Equal(Site.Dev, Assert.Single(await RowsAsync("/api/dev/site-fail")).Site);
        Assert.Equal(Site.Car, Assert.Single(await RowsAsync("/api/car/literal-fail")).Site);
        Assert.Equal(Site.Lan, Assert.Single(await RowsAsync("/api/admin/lan/admin-fail")).Site);
    }

    [DbFact]
    public async Task A_site_that_is_not_one_of_the_four_is_no_site()
    {
        await using var host = await StartAsync();

        // The value is client input: only exact keys count. (Each has a route of its own, since a group keeps the
        // site of its first error.)
        using var upper = await host.Client.GetAsync("/api/Lan/odd-fail");
        using var other = await host.Client.GetAsync("/api/nonsense/odder-fail");

        Assert.Null(Assert.Single(await RowsAsync("/api/Lan/odd-fail")).Site);
        Assert.Null(Assert.Single(await RowsAsync("/api/nonsense/odder-fail")).Site);
    }

    [DbFact]
    public async Task The_same_exception_on_a_different_route_is_a_second_row()
    {
        await using var host = await StartAsync();

        using var a = await host.Client.GetAsync("/fail/route-x");
        using var b = await host.Client.GetAsync("/fail-b/route-x");

        await using var db = database.Core();
        var fingerprints = await db.ServerErrors
            .Where(e => e.Path == "/fail/route-x" || e.Path == "/fail-b/route-x")
            .Select(e => e.Fingerprint)
            .ToListAsync();
        Assert.Equal(2, fingerprints.Distinct().Count());
    }

    [DbFact]
    public async Task The_query_string_is_not_stored()
    {
        await using var host = await StartAsync();

        using var response = await host.Client.GetAsync("/query?email=a@b.c&token=secret-token");

        var row = Assert.Single(await RowsAsync("/query"));
        Assert.Equal("/query", row.Path);
        Assert.DoesNotContain("a@b.c", row.Path + row.Message + row.Stack + row.UserAgent);
        Assert.DoesNotContain("secret-token", row.Path + row.Message + row.Stack + row.UserAgent);
    }

    [DbFact]
    public async Task A_20000_character_message_is_truncated_and_the_stack_is_bounded()
    {
        await using var host = await StartAsync();

        using var response = await host.Client.GetAsync("/long");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var row = Assert.Single(await RowsAsync("/long"));
        Assert.Equal(ServerErrorStore.MaxMessage, row.Message.Length);
        Assert.True(row.Stack.Length <= ServerErrorStore.MaxStack);
    }

    [DbFact]
    public async Task The_user_agent_is_stored_and_cut()
    {
        await using var host = await StartAsync();
        using var request = host.Request(HttpMethod.Get, "/fail/ua");
        request.Headers.TryAddWithoutValidation("User-Agent", new string('u', 1_000));

        using var response = await host.Client.SendAsync(request);

        var row = Assert.Single(await RowsAsync("/fail/ua"));
        Assert.Equal(ServerErrorStore.MaxUserAgent, row.UserAgent?.Length);
    }

    [DbFact]
    public async Task A_database_that_is_down_still_gives_a_500_problem_in_under_3_seconds()
    {
        // Nothing listens on port 1, so the connection is refused.
        await using var host = await StartAsync("Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=1");
        var clock = Stopwatch.StartNew();

        using var response = await host.Client.GetAsync("/fail/db-down");

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(host.Logs.Lines, l => l.Message.Contains("Could not record a server error"));
    }

    [DbFact]
    public async Task A_host_on_the_test_database_waits_out_a_write_that_is_slow()
    {
        await using var host = await StartAsync();
        // Another connection holds the table for 3 seconds, longer than the production limit of 2: a slow write, as on a busy machine.
        await using var locker = database.Core();
        await using var transaction = await locker.Database.BeginTransactionAsync();
        await locker.Database.ExecuteSqlRawAsync("LOCK TABLE core.server_errors IN ACCESS EXCLUSIVE MODE");

        var request = host.Client.GetAsync("/fail/slow-write");
        await Task.Delay(TimeSpan.FromSeconds(3));
        await transaction.CommitAsync();
        using var response = await request;

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var rows = await RowsAsync("/fail/slow-write");
        Assert.True(rows.Count == 1, $"expected one row, found {rows.Count}; log: {string.Join(" || ", host.Logs.Lines)}");
    }

    [DbFact]
    public async Task A_client_abort_records_nothing_and_still_returns_false()
    {
        await using var host = await StartAsync();
        var recorder = new ServerErrorRecorder(host.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ServerErrorRecorder>.Instance);
        using var aborted = new CancellationTokenSource();
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };
        context.Request.Path = "/fail/aborted";
        await aborted.CancelAsync();

        var handled = await recorder.TryHandleAsync(context, new OperationCanceledException(aborted.Token), CancellationToken.None);

        Assert.False(handled);
        Assert.Empty(await RowsAsync("/fail/aborted"));
    }

    [DbFact]
    public async Task A_cancellation_that_is_not_a_client_abort_is_recorded()
    {
        await using var host = await StartAsync();
        // This one is built by hand to be called directly with a context that is not a client abort. Its limit is LongLimit, as the
        // host's own recorder has, so a miss is a real failure, and the host's log, which holds the recorder's own reason, is in the message.
        var recorder = new ServerErrorRecorder(
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            host.Services.GetRequiredService<ILogger<ServerErrorRecorder>>())
        {
            Limit = LongLimit,
        };
        var context = new DefaultHttpContext();
        context.Request.Path = "/fail/not-aborted";

        var handled = await recorder.TryHandleAsync(context, new OperationCanceledException("internal timeout"), CancellationToken.None);

        Assert.False(handled);
        var rows = await RowsAsync("/fail/not-aborted");
        Assert.True(rows.Count == 1, $"expected one row, found {rows.Count}; log: {string.Join(" || ", host.Logs.Lines)}");
    }

    [DbFact]
    public async Task The_limit_is_2_seconds_and_cuts_off_a_server_that_goes_quiet()
    {
        // A server that accepts the connection and never answers, as the recorder's comment describes: the driver's own timeout (30 s
        // here) must not be what ends the wait, the recorder's limit is.
        using var quiet = new TcpListener(IPAddress.Loopback, 0);
        quiet.Start();
        var port = ((IPEndPoint)quiet.LocalEndpoint).Port;
        await using var host = await StartAsync($"Host=127.0.0.1;Port={port};Username=x;Password=x;Database=x;Timeout=30;Command Timeout=30");
        var scopes = host.Services.GetRequiredService<IServiceScopeFactory>();
        var logger = host.Services.GetRequiredService<ILogger<ServerErrorRecorder>>();
        var context = new DefaultHttpContext();
        context.Request.Path = "/fail/quiet";

        // EF's first use in this process (its services and the data model) is in-process work that opens no connection. It is done
        // before the clock starts, so the recorder's 2 seconds go to waiting for the server, and the failure logged is the
        // TimeoutException of that wait and not a slow start (issue #88).
        await using (var warm = scopes.CreateAsyncScope())
        {
            Assert.NotNull(warm.ServiceProvider.GetRequiredService<CoreDbContext>().Model);
        }

        // The recorder as production builds it: no Limit set.
        var recorder = new ServerErrorRecorder(scopes, logger);
        var clock = Stopwatch.StartNew();
        var handled = await recorder.TryHandleAsync(context, new InvalidOperationException("quiet"), CancellationToken.None);
        clock.Stop();

        Assert.False(handled);
        // What this pins: the production constant is 2 seconds, and a recorder built without a Limit uses exactly it.
        Assert.Equal(TimeSpan.FromSeconds(2), ServerErrorRecorder.RecordTimeout);
        Assert.Equal(ServerErrorRecorder.RecordTimeout, recorder.Limit);
        // It waited the 2 seconds (not less, so the limit is not 0) and gave up well before the driver's 30 (so the recorder's limit ended the
        // wait, not the driver's). The ceiling is loose on purpose: a loaded machine must not fail this on scheduling delay.
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(10));
        Assert.Contains(host.Logs.Lines, l => l.Message.Contains("Could not record a server error") && l.Message.Contains("TimeoutException"));
    }
}
