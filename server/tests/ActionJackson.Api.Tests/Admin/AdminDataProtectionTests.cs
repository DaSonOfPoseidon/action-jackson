using System.Net;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The keys that protect the auth and antiforgery cookies live in core.data_protection_keys, not in the
// process: a restart, or a second API instance on the same database, still reads a cookie. Its own class, so
// its own database: the key ring it checks must be the one these two instances made.
public class AdminDataProtectionTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [DbFact]
    public async Task A_second_instance_on_the_same_database_accepts_the_first_ones_cookie()
    {
        using var first = new AdminHost(database);
        var user = await first.CreateUserAsync();
        var session = first.NewSession();
        using var login = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        // A new process, started after the first has stored its key.
        using var second = new AdminHost(database);
        var carried = second.NewSession(session.Client);
        foreach (var (name, value) in session.Cookies)
        {
            carried.Cookies[name] = value;
        }

        using var me = await carried.Get("/api/admin/auth/me");

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(user.Email, (await AdminSession.Json(me)).GetProperty("email").GetString());

        // The antiforgery cookie and token carry over as well: the second instance accepts a logout.
        using var logout = await carried.Post("/api/admin/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
    }

    [DbFact]
    public async Task The_keys_are_stored_in_the_database()
    {
        using var host = new AdminHost(database);
        var user = await host.CreateUserAsync();
        using var login = await host.NewSession().SignIn(user.Email!);

        await using var core = database.Core();
        var keys = await core.DataProtectionKeys.ToListAsync();

        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.Contains("<key ", key.Xml, StringComparison.Ordinal));
    }
}
