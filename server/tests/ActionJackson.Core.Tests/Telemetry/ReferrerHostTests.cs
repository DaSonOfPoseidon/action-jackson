using ActionJackson.Core.Telemetry;

namespace ActionJackson.Core.Tests.Telemetry;

public class ReferrerHostTests
{
    [Theory]
    [InlineData("https://www.google.com/search?q=x", "www.google.com")]
    [InlineData("HTTPS://News.Example.COM/Path", "news.example.com")]
    [InlineData("http://example.org:8080/x", "example.org")]
    [InlineData("https://user:pass@example.net/x", "example.net")]
    public void Only_the_lower_case_host_is_kept(string referrer, string expected) =>
        Assert.Equal(expected, ReferrerHost.Of(referrer, Site.Lan));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/x")]
    [InlineData("data:text/html,x")]
    [InlineData("android-app://com.google.android.googlequicksearchbox")]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("//example.com/x")]
    [InlineData("https://")]
    public void Anything_that_is_not_an_http_address_is_nothing(string? referrer) =>
        Assert.Null(ReferrerHost.Of(referrer, Site.Lan));

    [Theory]
    [InlineData("https://lan.actionjacksoninstalls.com/about")]
    [InlineData("http://lan.localhost:8080/")]
    [InlineData("https://LAN.ActionJacksonInstalls.com/")]
    public void The_sites_own_hosts_are_nothing(string referrer) =>
        Assert.Null(ReferrerHost.Of(referrer, Site.Lan));

    [Theory]
    [InlineData("https://actionjacksoninstalls.com/")]
    [InlineData("https://www.actionjacksoninstalls.com/x")]
    [InlineData("http://localhost:4200/")]
    [InlineData("http://www.localhost/")]
    public void The_main_sites_own_hosts_include_its_www_forms(string referrer) =>
        Assert.Null(ReferrerHost.Of(referrer, Site.Main));

    [Fact]
    public void Another_sites_host_is_a_real_referrer()
    {
        Assert.Equal("car.actionjacksoninstalls.com", ReferrerHost.Of("https://car.actionjacksoninstalls.com/", Site.Lan));
        Assert.Equal("actionjacksoninstalls.com", ReferrerHost.Of("https://actionjacksoninstalls.com/", Site.Lan));
    }

    [Fact]
    public void A_huge_referrer_is_nothing() =>
        Assert.Null(ReferrerHost.Of("https://example.com/" + new string('a', 5000), Site.Lan));

    [Fact]
    public void Every_site_has_hosts()
    {
        foreach (var site in Enum.GetValues<Site>())
        {
            Assert.NotEmpty(SiteHosts.Of(site));
        }
    }
}
