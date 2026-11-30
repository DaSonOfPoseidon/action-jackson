using System.Globalization;
using System.Net;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// Three failed sign-ins from one client address in 15 minutes, then 429 for the rest of the window. The clock is
// the test's, so the window is crossed without waiting. Each test uses addresses and emails of its own.
public class AdminLoginThrottleTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string Sentence = "Too many failed sign-in attempts from this IP, please try again in 15 minutes.";

    private readonly AdminHost host = new(database);

    public void Dispose() => host.Dispose();

    private async Task FailThree(AdminSession session, string email)
    {
        for (var i = 0; i < 3; i++)
        {
            using var wrong = await session.Login(email, "not the password " + i);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }
    }

    [DbFact]
    public async Task The_fourth_attempt_is_a_429_even_with_the_right_password_and_it_is_not_checked_against_the_account()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();
        await FailThree(session, user.Email!);

        using var blocked = await session.Login(user.Email!);

        var problem = await FormsHost.AssertProblem(blocked, HttpStatusCode.TooManyRequests);
        Assert.Equal(Sentence, problem.GetProperty("detail").GetString());
        Assert.DoesNotContain(AdminSession.AuthCookie, session.Cookies.Keys);
        var seconds = int.Parse(Assert.Single(blocked.Headers.GetValues("Retry-After")), CultureInfo.InvariantCulture);
        Assert.InRange(seconds, 1, 15 * 60);

        // Identity never saw the 429: the account counted three failures, not four, and is not locked.
        var row = await host.FindUserAsync(user.Email!);
        Assert.Equal(3, row.AccessFailedCount);
        Assert.Null(row.LockoutEnd);
    }

    [DbFact]
    public async Task The_address_is_allowed_again_after_fifteen_minutes()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();
        await FailThree(session, user.Email!);

        host.Time.Advance(TimeSpan.FromMinutes(14) + TimeSpan.FromSeconds(59));
        using var stillBlocked = await session.Login(user.Email!);
        Assert.Equal(HttpStatusCode.TooManyRequests, stillBlocked.StatusCode);

        host.Time.Advance(TimeSpan.FromSeconds(2));
        using var allowed = await session.Login(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
    }

    [DbFact]
    public async Task Another_client_address_is_not_affected()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();
        await FailThree(session, user.Email!);

        var other = host.NewSession();
        using var login = await other.SignIn(user.Email!);

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    [DbFact]
    public async Task Successes_between_failures_neither_count_nor_reset()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();

        using var first = await session.Login(user.Email!, "wrong one");
        using var success = await session.Login(user.Email!);
        using var second = await session.Login(user.Email!, "wrong two");
        using var success2 = await session.Login(user.Email!);
        using var third = await session.Login(user.Email!, "wrong three");
        using var blocked = await session.Login(user.Email!);

        Assert.Equal(
            [
                HttpStatusCode.Unauthorized,
                HttpStatusCode.NoContent,
                HttpStatusCode.Unauthorized,
                HttpStatusCode.NoContent,
                HttpStatusCode.Unauthorized,
                HttpStatusCode.TooManyRequests,
            ],
            new[] { first, success, second, success2, third, blocked }.Select(response => response.StatusCode));
    }

    [DbFact]
    public async Task Only_failures_count_so_many_successes_never_block()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();

        for (var i = 0; i < 6; i++)
        {
            using var success = await session.Login(user.Email!);
            Assert.Equal(HttpStatusCode.NoContent, success.StatusCode);
        }
    }

    [DbFact]
    public async Task A_refused_request_for_a_bad_body_or_an_unknown_email_is_counted_by_its_outcome_only()
    {
        var session = host.NewSession();
        using var setup = await session.FetchToken();

        // A 400 is not a failed sign-in, however often it comes.
        for (var i = 0; i < 5; i++)
        {
            using var bad = await session.Login("", "");
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }

        // An unknown email is one.
        for (var i = 0; i < 3; i++)
        {
            using var unknown = await session.Login(AdminHost.NewEmail(), "whatever password");
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        }

        using var blocked = await session.Login(AdminHost.NewEmail());
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [DbFact]
    public async Task A_request_without_the_edge_key_is_counted_by_its_connection_not_by_a_forwarded_address()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();

        // No X-Edge-Key: the forwarded address is ignored, and every request is the same connection (the test
        // server has one address for all). A new forged address each time buys nothing. Without the key the edge's
        // X-Client-Proto is ignored too, so the request is made over https itself (a direct TLS connection).
        void Untrusted(HttpRequestMessage request, string forged)
        {
            request.RequestUri = new Uri("https://admin.localhost" + request.RequestUri!.OriginalString);
            request.Headers.Remove("X-Edge-Key");
            request.Headers.Remove("X-Client-IP");
            request.Headers.TryAddWithoutValidation("X-Client-IP", forged);
        }

        using var token = await session.Send(HttpMethod.Get, "/api/admin/auth/antiforgery", null, false, configure: r => Untrusted(r, "198.18.0.1"));
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            var forged = $"198.18.0.{10 + i}";
            using var response = await session.Post(
                "/api/admin/auth/login",
                AdminSession.Credentials(user.Email, "wrong password " + i),
                configure: r => Untrusted(r, forged));
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests],
            statuses);
    }

    [DbFact]
    public async Task A_burst_of_parallel_attempts_from_one_address_cannot_get_past_the_limit()
    {
        var user = await host.CreateUserAsync();
        var client = FormsHost.NewClient();
        var sessions = Enumerable.Range(0, 12).Select(_ => host.NewSession(client)).ToList();
        foreach (var session in sessions)
        {
            using var token = await session.FetchToken();
        }

        var responses = await Task.WhenAll(sessions.Select(async (session, i) =>
        {
            using var response = await session.Login(user.Email!, "wrong in parallel " + i);
            return response.StatusCode;
        }));

        Assert.Equal(3, responses.Count(status => status == HttpStatusCode.Unauthorized));
        Assert.Equal(9, responses.Count(status => status == HttpStatusCode.TooManyRequests));
        Assert.Equal(3, (await host.FindUserAsync(user.Email!)).AccessFailedCount);
    }
}
