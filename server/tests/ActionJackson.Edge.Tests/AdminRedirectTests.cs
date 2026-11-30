using System.Net;

namespace ActionJackson.Edge.Tests;

// The /admin prefix redirects through the whole edge (host, raw request target, 301), not only the rules.
public class AdminRedirectTests
{
    [Theory]
    [InlineData("actionjacksoninstalls.com", "/admin", "https://admin.actionjacksoninstalls.com/")]
    [InlineData("actionjacksoninstalls.com", "/admin/quotes?y=1", "https://admin.actionjacksoninstalls.com/quotes?y=1")]
    [InlineData("actionjacksoninstalls.com", "/admin/x%20y?q=%2F", "https://admin.actionjacksoninstalls.com/x%20y?q=%2F")]
    [InlineData("admin.actionjacksoninstalls.com", "/admin/quotes/7?y=1", "https://admin.actionjacksoninstalls.com/quotes/7?y=1")]
    [InlineData("admin.actionjacksoninstalls.com", "/admin", "https://admin.actionjacksoninstalls.com/")]
    [InlineData("www.actionjacksoninstalls.com", "/admin/x", "https://admin.actionjacksoninstalls.com/x")]
    public async Task The_admin_prefix_is_stripped_in_one_301(string host, string target, string location)
    {
        await using var edge = await EdgeHost.StartAsync();

        var response = await edge.GetAsync(target, host);

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal(location, response.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("actionjacksoninstalls.com", "/adminx")]
    [InlineData("actionjacksoninstalls.com", "/administrator")]
    [InlineData("admin.actionjacksoninstalls.com", "/administrator")]
    [InlineData("admin.actionjacksoninstalls.com", "/login")]
    public async Task A_path_that_only_starts_like_admin_is_not_redirected(string host, string target)
    {
        await using var edge = await EdgeHost.StartAsync();

        var response = await edge.GetAsync(target, host);

        Assert.NotEqual(HttpStatusCode.MovedPermanently, response.StatusCode);
    }
}
