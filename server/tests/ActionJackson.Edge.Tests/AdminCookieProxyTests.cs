using System.Net;
using Microsoft.AspNetCore.Http;

namespace ActionJackson.Edge.Tests;

// The admin site signs in with cookies and an antiforgery header through the edge's /api proxy
// (invariant 3 depends on them arriving). The proxy must not eat, merge or rewrite any of them.
public class AdminCookieProxyTests
{
    private const string Admin = "admin.actionjacksoninstalls.com";

    private static async Task<(EdgeHost Host, FakeApi Api)> StartAsync(Func<HttpContext, Task>? handler = null)
    {
        var api = await FakeApi.StartAsync(handler);
        var host = await EdgeHost.StartAsync(new WebRoot().WithSites("main", "admin"), api.Url);
        return (host, api);
    }

    [Theory]
    [InlineData(Admin)]
    [InlineData("admin.localhost:4200")]
    public async Task The_cookie_and_the_xsrf_header_reach_the_api_unchanged(string hostName)
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        var request = host.Request(HttpMethod.Post, "/api/admin/auth/logout", hostName);
        request.Headers.TryAddWithoutValidation("Cookie", "__Host-aj-admin=CfDJ8abc_-def; __Host-aj-af=CfDJ8xyz; XSRF-TOKEN=tok%2Fen==");
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", "CfDJ8-request_token==");
        request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "__Host-aj-admin=CfDJ8abc_-def; __Host-aj-af=CfDJ8xyz; XSRF-TOKEN=tok%2Fen==",
            api.Last.Header("Cookie"));
        Assert.Equal("CfDJ8-request_token==", api.Last.Header("X-XSRF-TOKEN"));
        Assert.Equal("/api/admin/auth/logout", api.Last.Path);
    }

    [Fact]
    public async Task Every_set_cookie_of_the_response_reaches_the_client_with_its_attributes()
    {
        const string auth = "__Host-aj-admin=CfDJ8abc; path=/; secure; samesite=strict; httponly";
        const string antiforgery = "__Host-aj-af=CfDJ8xyz; path=/; secure; samesite=strict; httponly";
        const string readable = "XSRF-TOKEN=CfDJ8tok; path=/; secure; samesite=strict";
        var (host, api) = await StartAsync(context =>
        {
            context.Response.StatusCode = 204;
            context.Response.Headers.Append("Set-Cookie", new Microsoft.Extensions.Primitives.StringValues([auth, antiforgery, readable]));
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        await using var _ = host;
        await using var __ = api;

        var response = await host.GetAsync("/api/admin/auth/antiforgery", Admin);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([auth, antiforgery, readable], response.Headers.GetValues("Set-Cookie"));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task A_cookie_of_the_client_is_not_stored_or_replayed_between_requests()
    {
        // The forwarder's handler has UseCookies = false: a Set-Cookie answer is never kept by the edge and
        // sent with another visitor's request.
        var (host, api) = await StartAsync(context =>
        {
            context.Response.Headers.Append("Set-Cookie", "__Host-aj-admin=first; path=/; secure; samesite=strict; httponly");
            return Task.CompletedTask;
        });
        await using var _ = host;
        await using var __ = api;

        await host.GetAsync("/api/admin/auth/me", Admin);
        await host.GetAsync("/api/admin/auth/me", Admin);

        Assert.All(api.Requests, request => Assert.False(request.Has("Cookie")));
    }
}
