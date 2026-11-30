using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Admin;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Admin;

// Every sign-in event leaves one row in core.audit_log, and no secret is in any of them. Each test finds its rows
// by its own emails, so the rows of the other tests of the class (one database) never count.
public class AdminAuditTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string Secret = "Zq9-this-password-must-never-be-logged";

    private readonly AdminHost host = new(database);

    public void Dispose() => host.Dispose();

    private async Task<List<AuditLogEntry>> RowsFor(params string[] actors)
    {
        await using var core = database.Core();
        return await core.AuditLog.Where(row => actors.Contains(row.Actor)).OrderBy(row => row.Id).ToListAsync();
    }

    private static string Reason(AuditLogEntry row) => JsonDocument.Parse(row.Data).RootElement.GetProperty("reason").GetString()!;

    [DbFact]
    public async Task A_sign_in_writes_one_login_row_with_the_user_and_the_client_address()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();

        using var response = await session.SignIn(user.Email!);

        var row = Assert.Single(await RowsFor(user.Email!));
        Assert.Equal(AuditActions.Login, row.Action);
        Assert.Equal("user", row.EntityType);
        Assert.Equal(user.Id.ToString(), row.EntityId);
        Assert.Equal(session.Client, row.Ip);
        Assert.Null(row.Site);
        Assert.Equal("{}", JsonDocument.Parse(row.Data).RootElement.GetRawText());
        Assert.Equal(host.Time.GetUtcNow(), row.At);
    }

    [DbFact]
    public async Task A_wrong_password_writes_one_login_failed_row_with_a_reason_that_the_client_never_sees()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();

        using var response = await session.SignIn(user.Email!, Secret);

        var row = Assert.Single(await RowsFor(user.Email!));
        Assert.Equal(AuditActions.LoginFailed, row.Action);
        Assert.Equal(user.Id.ToString(), row.EntityId);
        Assert.Equal("bad-password", Reason(row));
        Assert.DoesNotContain("bad-password", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [DbFact]
    public async Task An_unknown_email_is_a_login_failed_row_with_no_entity_id()
    {
        var email = AdminHost.NewEmail();

        using var response = await host.NewSession().SignIn(email, Secret);

        var row = Assert.Single(await RowsFor(email));
        Assert.Equal(AuditActions.LoginFailed, row.Action);
        Assert.Equal("", row.EntityId);
        Assert.Equal("unknown-user", Reason(row));
    }

    [DbFact]
    public async Task A_user_with_no_role_is_a_login_failed_row()
    {
        var user = await host.CreateUserAsync();
        await using (var scope = host.Forms.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var found = await users.FindByEmailAsync(user.Email!);
            await users.RemoveFromRoleAsync(found!, AdminRoles.Admin);
        }

        using var response = await host.NewSession().SignIn(user.Email!);

        var row = Assert.Single(await RowsFor(user.Email!));
        Assert.Equal(AuditActions.LoginFailed, row.Action);
        Assert.Equal("no-role", Reason(row));
    }

    [DbFact]
    public async Task The_fifth_wrong_password_writes_a_lockout_row_and_later_attempts_say_locked()
    {
        var user = await host.CreateUserAsync();
        for (var i = 0; i < 5; i++)
        {
            using var wrong = await host.NewSession().SignIn(user.Email!, Secret + i);
        }

        using var whileLocked = await host.NewSession().SignIn(user.Email!);

        var rows = await RowsFor(user.Email!);
        Assert.Equal(
            [
                AuditActions.LoginFailed, AuditActions.LoginFailed, AuditActions.LoginFailed, AuditActions.LoginFailed,
                AuditActions.LoginFailed, AuditActions.Lockout, AuditActions.LoginFailed,
            ],
            rows.Select(row => row.Action));
        Assert.Equal(user.Id.ToString(), rows[5].EntityId);
        Assert.Equal("locked", Reason(rows[6]));
    }

    [DbFact]
    public async Task A_sign_out_writes_one_logout_row()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var login = await session.SignIn(user.Email!);

        using var logout = await session.Post("/api/admin/auth/logout");

        var rows = await RowsFor(user.Email!);
        Assert.Equal([AuditActions.Login, AuditActions.Logout], rows.Select(row => row.Action));
        Assert.Equal(user.Id.ToString(), rows[1].EntityId);
        Assert.Equal(session.Client, rows[1].Ip);
    }

    [DbFact]
    public async Task A_throttled_attempt_and_a_bad_request_write_nothing()
    {
        var email = AdminHost.NewEmail();
        var session = host.NewSession();
        using var token = await session.FetchToken();
        for (var i = 0; i < 3; i++)
        {
            using var wrong = await session.Login(email, Secret);
        }

        using var throttled = await session.Login(email, Secret);
        using var bad = await host.NewSession().Post("/api/admin/auth/login", new JsonObject(), withToken: false);

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(3, (await RowsFor(email)).Count);
    }

    [DbFact]
    public async Task No_row_holds_a_password_a_token_or_a_cookie()
    {
        var user = await host.CreateUserAsync();
        var email = AdminHost.NewEmail();
        var session = host.NewSession();
        using var wrong = await session.SignIn(user.Email!, Secret);
        using var unknown = await session.Login(email, Secret);
        using var login = await session.Login(user.Email!);
        var cookie = session.Cookies[AdminSession.AuthCookie];
        var token = session.Token;
        using var logout = await session.Post("/api/admin/auth/logout");

        var rows = await RowsFor(user.Email!, email);

        Assert.Equal(4, rows.Count);
        foreach (var row in rows)
        {
            var text = string.Join(" ", row.Actor, row.Action, row.EntityType, row.EntityId, row.Data, row.Ip);
            Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(AdminHost.Password, text, StringComparison.Ordinal);
            Assert.DoesNotContain(cookie, text, StringComparison.Ordinal);
            Assert.DoesNotContain(token!, text, StringComparison.Ordinal);
        }
    }
}
