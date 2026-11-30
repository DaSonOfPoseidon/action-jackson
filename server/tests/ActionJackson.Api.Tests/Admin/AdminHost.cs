using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Admin;

// The real Program on a test database, reached over plain http like the real edge-to-API hop (the browser's https is
// told by X-Client-Proto, which every AdminSession request carries; the cookies are Secure). It keeps
// no cookies itself: each AdminSession has a jar of its own, which a test can read and edit (a tampered or
// replayed cookie), the way a browser's would be.
internal sealed class AdminHost : IDisposable
{
    public const string Password = "correct horse battery staple";

    public AdminHost(TestDatabase database, Action<IServiceCollection>? configure = null)
    {
        Database = database;
        Forms = new FormsHost(
            database,
            configure,
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://admin.localhost"), HandleCookies = false });
    }

    public TestDatabase Database { get; }

    public FormsHost Forms { get; }

    public ManualTime Time => Forms.Time;

    // The cookie handler and the security-stamp check read the injected clock, and a request at the very instant
    // of the sign-in is not checked again (nothing has elapsed). Tests that change an account behind a signed-in
    // session call this first, as a real request a moment later would.
    public void TimePasses() => Time.Advance(TimeSpan.FromSeconds(2));

    public static string NewEmail() => $"admin-{Guid.NewGuid():N}@example.com";

    public AdminSession NewSession(string? client = null) => new(this, client ?? FormsHost.NewClient());

    // A user with the roles (the admin role unless told otherwise), made through UserManager like the CLI does.
    public async Task<AppUser> CreateUserAsync(string? email = null, string password = Password, params string[] roles)
    {
        await using var scope = Forms.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        email ??= NewEmail();
        var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        foreach (var role in roles.Length == 0 ? [AdminRoles.Admin] : roles)
        {
            Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        }

        return user;
    }

    // Puts the end of a lockout in the past: the stand-in for 30 minutes passing, since Identity reads the
    // system clock, not the test's TimeProvider.
    public async Task EndLockoutAsync(string email)
    {
        await using var core = Database.Core();
        var user = await core.Users.SingleAsync(u => u.Email == email);
        user.LockoutEnd = DateTimeOffset.UtcNow.AddSeconds(-1);
        await core.SaveChangesAsync();
    }

    public async Task<AppUser> FindUserAsync(string email)
    {
        await using var core = Database.Core();
        return await core.Users.AsNoTracking().SingleAsync(u => u.Email == email);
    }

    public void Dispose() => Forms.Dispose();
}

// One browser: a cookie jar and a client address. Every request is a trusted edge request from that address.
internal sealed class AdminSession(AdminHost host, string client)
{
    public const string AuthCookie = "__Host-aj-admin";
    public const string AntiforgeryCookie = "__Host-aj-af";
    public const string TokenCookie = "XSRF-TOKEN";
    public const string TokenHeader = "X-XSRF-TOKEN";

    public string Client { get; } = client;

    // Name to the value as the server wrote it (still percent-encoded, as a browser stores it).
    public Dictionary<string, string> Cookies { get; } = new(StringComparer.Ordinal);

    // The Set-Cookie lines of the last response.
    public IReadOnlyList<string> SetCookies { get; private set; } = [];

    // What Angular does: the readable cookie, decoded, sent back in the header.
    public string? Token => Cookies.TryGetValue(TokenCookie, out var value) ? Uri.UnescapeDataString(value) : null;

    public Task<HttpResponseMessage> Get(string path, string? client = null) =>
        Send(HttpMethod.Get, path, body: null, withToken: false, client: client);

    public Task<HttpResponseMessage> Post(
        string path,
        JsonNode? body = null,
        bool withToken = true,
        string? client = null,
        Action<HttpRequestMessage>? configure = null) =>
        Send(HttpMethod.Post, path, body ?? new JsonObject(), withToken, client, configure);

    public async Task<HttpResponseMessage> Send(
        HttpMethod method,
        string path,
        JsonNode? body,
        bool withToken,
        string? client = null,
        Action<HttpRequestMessage>? configure = null)
    {
        var request = host.Forms.Request(method, path, client ?? Client);

        // What the edge adds on the tunnel listener: the browser spoke https, the hop to the API does not.
        request.Headers.TryAddWithoutValidation(EdgeOptions.ProtoHeader, "https");
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        if (Cookies.Count > 0)
        {
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
        }

        if (withToken && Token is { } token)
        {
            request.Headers.TryAddWithoutValidation(TokenHeader, token);
        }

        configure?.Invoke(request);
        return await SendRaw(request);
    }

    // The request as built, for a test that edits it first. The response's cookies still go into the jar.
    public async Task<HttpResponseMessage> SendRaw(HttpRequestMessage request)
    {
        var response = await host.Forms.Client.SendAsync(request);
        SetCookies = response.Headers.TryGetValues("Set-Cookie", out var lines) ? [.. lines] : [];
        foreach (var line in SetCookies)
        {
            Absorb(line);
        }

        return response;
    }

    public Task<HttpResponseMessage> FetchToken() => Get("/api/admin/auth/antiforgery");

    public Task<HttpResponseMessage> Login(string email, string password = AdminHost.Password, string? client = null) =>
        Post("/api/admin/auth/login", Credentials(email, password), client: client);

    // The antiforgery cookies, then the sign-in. The caller asserts the status.
    public async Task<HttpResponseMessage> SignIn(string email, string password = AdminHost.Password)
    {
        using var token = await FetchToken();
        return await Login(email, password);
    }

    public static JsonObject Credentials(string? email, string? password) =>
        new() { ["email"] = email, ["password"] = password };

    private void Absorb(string line)
    {
        var parts = line.Split(';', StringSplitOptions.TrimEntries);
        var pair = parts[0];
        var equals = pair.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0)
        {
            return;
        }

        var name = pair[..equals];
        var value = pair[(equals + 1)..];
        var expired = parts.Skip(1).Any(attribute =>
            attribute.StartsWith("expires=", StringComparison.OrdinalIgnoreCase)
            && DateTimeOffset.TryParse(attribute["expires=".Length..], out var at)
            && at < DateTimeOffset.UtcNow);
        if (value.Length == 0 || expired)
        {
            Cookies.Remove(name);
        }
        else
        {
            Cookies[name] = value;
        }
    }

    public static async Task<JsonElement> Json(HttpResponseMessage response) => await FormsHost.Json(response);

    // The problem document without its traceId, as text: two answers that must not differ compare equal.
    public static async Task<string> ProblemWithoutTrace(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body.Remove("traceId");
        return body.ToJsonString();
    }
}
