using ActionJackson.Edge.Platform;
using Microsoft.Extensions.Primitives;
using ApiEdgeOptions = ActionJackson.Api.Platform.EdgeOptions;

namespace ActionJackson.Edge.Tests;

// The visitor's country, for the telemetry beacon. Cloudflare sets CF-IPCountry; it is trusted only on the tunnel
// listener (cloudflared's, the one place a Cloudflare header is real), and the edge sends its own X-Client-Country.
public class ClientCountryTests
{
    private const string Lan = "lan.actionjacksoninstalls.com";

    private static async Task<(EdgeHost Host, FakeApi Api)> StartAsync()
    {
        var api = await FakeApi.StartAsync();
        var host = await EdgeHost.StartAsync(new WebRoot().WithSites("main", "lan"), api.Url);
        return (host, api);
    }

    [Theory]
    [InlineData("US", "US")]
    [InlineData("us", "US")]
    [InlineData("De", "DE")]
    public void A_two_letter_code_on_the_tunnel_port_is_sent_upper_case(string header, string expected) =>
        Assert.Equal(expected, ClientIpSource.Country(EdgeHost.TunnelPort, EdgeHost.TunnelPort, new StringValues(header)));

    [Theory]
    [InlineData("XX")]
    [InlineData("xx")]
    [InlineData("T1")]
    [InlineData("USA")]
    [InlineData("U")]
    [InlineData("U1")]
    [InlineData("1U")]
    [InlineData("")]
    [InlineData(" US")]
    [InlineData("US ")]
    [InlineData("Ú")]
    [InlineData("ÜÜ")]
    [InlineData("US,DE")]
    public void Anything_but_two_ascii_letters_that_is_not_unknown_or_tor_is_nothing(string header) =>
        Assert.Null(ClientIpSource.Country(EdgeHost.TunnelPort, EdgeHost.TunnelPort, new StringValues(header)));

    [Fact]
    public void Two_values_are_nothing() =>
        Assert.Null(ClientIpSource.Country(EdgeHost.TunnelPort, EdgeHost.TunnelPort, new StringValues(["US", "DE"])));

    [Fact]
    public void No_value_is_nothing() =>
        Assert.Null(ClientIpSource.Country(EdgeHost.TunnelPort, EdgeHost.TunnelPort, StringValues.Empty));

    [Fact]
    public void The_lan_port_never_has_a_country() =>
        Assert.Null(ClientIpSource.Country(EdgeHost.LanPort, EdgeHost.TunnelPort, new StringValues("US")));

    [Fact]
    public void The_header_names_match_the_apis() =>
        Assert.Equal(ApiEdgeOptions.CountryHeader, EdgeHeaders.ClientCountry);

    [Fact]
    public async Task On_the_tunnel_port_a_cloudflare_country_becomes_x_client_country()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        var request = host.Request(HttpMethod.Get, "/api/lan/x", Lan, remote: "172.18.0.1", localPort: EdgeHost.TunnelPort);
        request.Headers.TryAddWithoutValidation("CF-IPCountry", "us");

        await host.Client.SendAsync(request);

        Assert.Equal("US", api.Last.Header("X-Client-Country"));
        Assert.Single(api.Last.Headers["X-Client-Country"]);
        Assert.False(api.Last.Has("CF-IPCountry"));
    }

    [Theory]
    [InlineData("XX")]
    [InlineData("T1")]
    [InlineData("USA")]
    [InlineData("U1")]
    public async Task On_the_tunnel_port_an_unknown_or_malformed_country_is_not_sent(string value)
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        var request = host.Request(HttpMethod.Get, "/api/lan/x", Lan, remote: "172.18.0.1", localPort: EdgeHost.TunnelPort);
        request.Headers.TryAddWithoutValidation("CF-IPCountry", value);

        await host.Client.SendAsync(request);

        Assert.False(api.Last.Has("X-Client-Country"));
        Assert.False(api.Last.Has("CF-IPCountry"));
    }

    [Fact]
    public async Task On_the_tunnel_port_two_country_headers_are_not_sent()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        var request = host.Request(HttpMethod.Get, "/api/lan/x", Lan, remote: "172.18.0.1", localPort: EdgeHost.TunnelPort);
        request.Headers.TryAddWithoutValidation("CF-IPCountry", ["US", "DE"]);

        await host.Client.SendAsync(request);

        Assert.False(api.Last.Has("X-Client-Country"));
    }

    [Fact]
    public async Task On_the_lan_port_a_client_sent_country_never_reaches_the_api()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        var request = host.Request(HttpMethod.Get, "/api/lan/x", Lan, remote: "203.0.113.9", localPort: EdgeHost.LanPort);
        request.Headers.TryAddWithoutValidation("CF-IPCountry", "US");
        request.Headers.TryAddWithoutValidation("X-Client-Country", "FR");

        await host.Client.SendAsync(request);

        Assert.False(api.Last.Has("X-Client-Country"));
        Assert.False(api.Last.Has("CF-IPCountry"));
    }

    [Fact]
    public async Task On_the_tunnel_port_a_client_sent_x_client_country_is_replaced_or_dropped()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;

        var forged = host.Request(HttpMethod.Get, "/api/lan/x", Lan, remote: "172.18.0.1", localPort: EdgeHost.TunnelPort);
        forged.Headers.TryAddWithoutValidation("X-Client-Country", "FR");
        await host.Client.SendAsync(forged);
        Assert.False(api.Last.Has("X-Client-Country"));

        var both = host.Request(HttpMethod.Get, "/api/lan/x", Lan, remote: "172.18.0.1", localPort: EdgeHost.TunnelPort);
        both.Headers.TryAddWithoutValidation("X-Client-Country", "FR");
        both.Headers.TryAddWithoutValidation("CF-IPCountry", "JP");
        await host.Client.SendAsync(both);
        Assert.Equal("JP", api.Last.Header("X-Client-Country"));
        Assert.Single(api.Last.Headers["X-Client-Country"]);
    }
}
