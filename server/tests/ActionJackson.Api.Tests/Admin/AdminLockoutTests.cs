using System.Net;
using ActionJackson.Data.Tests;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Tests.Admin;

// Five wrong passwords lock one account for 30 minutes. Each wrong attempt comes from an address of its own,
// so the per-address login throttle (3 failures) never trips before the account's lockout does.
public class AdminLockoutTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private readonly AdminHost host = new(database);

    public void Dispose() => host.Dispose();

    [DbFact]
    public void The_options_are_five_failures_for_thirty_minutes_for_every_user()
    {
        var lockout = host.Forms.Services.GetRequiredService<IOptions<IdentityOptions>>().Value.Lockout;

        Assert.Equal(5, lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(30), lockout.DefaultLockoutTimeSpan);
        Assert.True(lockout.AllowedForNewUsers);
    }

    [DbFact]
    public async Task The_sixth_attempt_with_the_right_password_is_refused_until_the_lockout_ends()
    {
        var user = await host.CreateUserAsync();
        for (var i = 0; i < 5; i++)
        {
            using var wrong = await host.NewSession().SignIn(user.Email!, "wrong password " + i);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var locked = await host.FindUserAsync(user.Email!);
        Assert.NotNull(locked.LockoutEnd);
        Assert.InRange(locked.LockoutEnd!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(30));

        using var refused = await host.NewSession().SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        await host.EndLockoutAsync(user.Email!);
        using var allowed = await host.NewSession().SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
    }

    [DbFact]
    public async Task A_success_resets_the_count_of_failures()
    {
        var user = await host.CreateUserAsync();
        for (var i = 0; i < 4; i++)
        {
            using var wrong = await host.NewSession().SignIn(user.Email!, "wrong password " + i);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using var right = await host.NewSession().SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);
        Assert.Equal(0, (await host.FindUserAsync(user.Email!)).AccessFailedCount);

        // Four more wrong ones do not lock it: the count started again from zero.
        for (var i = 0; i < 4; i++)
        {
            using var wrong = await host.NewSession().SignIn(user.Email!, "again wrong " + i);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using var stillOpen = await host.NewSession().SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, stillOpen.StatusCode);
    }

    [DbFact]
    public async Task A_failure_for_an_unknown_email_changes_no_account()
    {
        var user = await host.CreateUserAsync();

        using var response = await host.NewSession().SignIn(AdminHost.NewEmail(), "whatever password");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, (await host.FindUserAsync(user.Email!)).AccessFailedCount);
    }

    [DbFact]
    public async Task Wrong_guesses_sent_in_parallel_all_count_and_the_account_locks_at_five()
    {
        var user = await host.CreateUserAsync();
        var sessions = Enumerable.Range(0, 12).Select(_ => host.NewSession()).ToList();
        foreach (var session in sessions)
        {
            using var token = await session.FetchToken();
        }

        // Twelve guesses at once, each from an address of its own.
        var statuses = await Task.WhenAll(sessions.Select(async (session, i) =>
        {
            using var response = await session.Login(user.Email!, "wrong in parallel " + i);
            return response.StatusCode;
        }));

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.Unauthorized, status));
        var locked = await host.FindUserAsync(user.Email!);
        Assert.NotNull(locked.LockoutEnd);
        Assert.True(locked.LockoutEnd > DateTimeOffset.UtcNow);

        // Counted one by one, the fifth guess set the lockout (and Identity zeroes the count then), so the
        // right password is refused now. Counted in parallel without the turn-taking, the count would stay near 1.
        using var refused = await host.NewSession().SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }
}
