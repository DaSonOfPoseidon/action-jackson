using System.Net.Http.Json;
using System.Text.Json;
using ActionJackson.Api.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ActionJackson.Api.Tests.Platform;

// X-Client-Country is the visitor's country, told by the edge from Cloudflare's header. Like X-Client-IP it counts only
// on a request with exactly one valid X-Edge-Key, and is removed from the request either way.
public class ClientCountryTrustTests
{
    private static readonly string Key = PlatformHost.NewKey();

    private static void MapEcho(WebApplication app) =>
        app.MapGet("/echo", (HttpContext context) => Results.Json(new
        {
            country = context.GetClientCountry(),
            header = context.Request.Headers.ContainsKey("X-Client-Country"),
        }));

    private static async Task<JsonElement> EchoAsync(PlatformHost host, string? edgeKey, params string[] countries)
    {
        using var request = host.Request(HttpMethod.Get, "/echo", edgeKey: edgeKey, clientIps: "198.51.100.7");
        if (countries.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Client-Country", countries);
        }

        using var response = await host.Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        // Whatever the answer, a later handler cannot read the raw header.
        Assert.False(body.GetProperty("header").GetBoolean());
        return body;
    }

    private static string? CountryOf(JsonElement body) =>
        body.GetProperty("country").ValueKind == JsonValueKind.Null ? null : body.GetProperty("country").GetString();

    [Theory]
    [InlineData("US")]
    [InlineData("DE")]
    [InlineData("ZA")]
    public async Task A_valid_key_makes_a_two_letter_country_the_clients(string country)
    {
        await using var host = await PlatformHost.StartAsync(Key, MapEcho);

        Assert.Equal(country, CountryOf(await EchoAsync(host, Key, country)));
    }

    [Theory]
    [InlineData("us")]
    [InlineData("USA")]
    [InlineData("U")]
    [InlineData("U1")]
    [InlineData("T1")]
    [InlineData("XX")]
    [InlineData("1A")]
    [InlineData("")]
    [InlineData("ÜÜ")]
    [InlineData("US,DE")]
    public async Task A_valid_key_with_anything_but_two_known_upper_case_letters_gives_no_country(string country)
    {
        await using var host = await PlatformHost.StartAsync(Key, MapEcho);

        Assert.Null(CountryOf(await EchoAsync(host, Key, country)));
    }

    [Fact]
    public async Task Two_country_values_give_no_country()
    {
        await using var host = await PlatformHost.StartAsync(Key, MapEcho);

        Assert.Null(CountryOf(await EchoAsync(host, Key, "US", "DE")));
    }

    [Theory]
    [InlineData("wrong-key")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_country_without_a_valid_key_is_ignored(string? presented)
    {
        await using var host = await PlatformHost.StartAsync(Key, MapEcho);

        Assert.Null(CountryOf(await EchoAsync(host, presented, "US")));
    }

    [Fact]
    public async Task A_country_is_ignored_when_no_key_is_configured()
    {
        await using var host = await PlatformHost.StartAsync(null, MapEcho);

        Assert.Null(CountryOf(await EchoAsync(host, Key, "US")));
    }

    [Fact]
    public async Task A_request_with_no_country_header_has_none()
    {
        await using var host = await PlatformHost.StartAsync(Key, MapEcho);

        Assert.Null(CountryOf(await EchoAsync(host, Key)));
    }
}
