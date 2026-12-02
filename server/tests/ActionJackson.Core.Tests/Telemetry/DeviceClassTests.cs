using ActionJackson.Core.Telemetry;

namespace ActionJackson.Core.Tests.Telemetry;

public class DeviceClassTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36", "desktop")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15", "desktop")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0", "desktop")]
    [InlineData("Mozilla/5.0 (X11; CrOS x86_64 14541.0.0) AppleWebKit/537.36 Chrome/130.0 Safari/537.36", "desktop")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1", "mobile")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 Chrome/130.0 Mobile Safari/537.36", "mobile")]
    [InlineData("Mozilla/5.0 (Windows Phone 10.0; Android 6.0.1; Microsoft; Lumia 950) AppleWebKit/537.36 Mobile Safari/537.36", "mobile")]
    [InlineData("Mozilla/5.0 (iPad; CPU OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1", "tablet")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; SM-X900) AppleWebKit/537.36 Chrome/130.0 Safari/537.36", "tablet")]
    [InlineData("Mozilla/5.0 (Linux; Android 11; Tablet) AppleWebKit/537.36 Chrome/130.0 Mobile Safari/537.36", "tablet")]
    [InlineData("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", "bot")]
    [InlineData("Mozilla/5.0 AppleWebKit/537.36 (KHTML, like Gecko; compatible; bingbot/2.0)", "bot")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) HeadlessChrome/130.0 Safari/537.36", "bot")]
    [InlineData("Mozilla/5.0 (Linux; Android 11; moto g power) AppleWebKit/537.36 Chrome/130.0 Mobile Safari/537.36 Chrome-Lighthouse", "bot")]
    [InlineData("Mozilla/5.0 (compatible; AhrefsBot/7.0; +http://ahrefs.com/robot/)", "bot")]
    [InlineData("curl/8.5.0", "bot")]
    [InlineData("Wget/1.21", "bot")]
    [InlineData("python-requests/2.31", "bot")]
    [InlineData("Slackbot-LinkExpanding 1.0", "bot")]
    [InlineData("", "other")]
    [InlineData("   ", "other")]
    [InlineData(null, "other")]
    [InlineData("SomeSmartFridge/1.0", "other")]
    public void It_classifies_a_user_agent(string? userAgent, string expected) =>
        Assert.Equal(expected, DeviceClass.Of(userAgent));

    [Fact]
    public void A_bot_wins_over_a_mobile_marker() =>
        Assert.Equal("bot", DeviceClass.Of("Mozilla/5.0 (Linux; Android 6.0.1; Nexus 5X) Mobile Safari/537.36 (compatible; Googlebot/2.1)"));

    [Fact]
    public void It_is_case_insensitive() =>
        Assert.Equal("mobile", DeviceClass.Of("MOZILLA/5.0 (IPHONE; CPU IPHONE OS 17_0 LIKE MAC OS X)"));

    [Fact]
    public void A_very_long_user_agent_is_classified_without_failing() =>
        Assert.Equal("other", DeviceClass.Of(new string('a', 100_000)));
}
