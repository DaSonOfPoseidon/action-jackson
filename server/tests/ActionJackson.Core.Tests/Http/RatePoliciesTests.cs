using System.Net;
using ActionJackson.Core.Http;

namespace ActionJackson.Core.Tests.Http;

public class RatePoliciesTests
{
    [Fact]
    public void There_are_exactly_the_nine_policies_with_their_numbers()
    {
        var shown = RatePolicies.All.Select(p => $"{p.Name}:{p.PermitLimit}:{p.Window.TotalSeconds}").Order().ToArray();

        Assert.Equal(
            [
                "admin:100:900",
                "beacon:60:60",
                "booking:5:900",
                "catalog-read:30:60",
                "consultation-create:3:900",
                "download:100:300",
                "quote-calculate:30:60",
                "quote-create:3:900",
                "upload:20:900",
            ],
            shown);
    }

    [Fact]
    public void The_two_offline_policies_have_the_apis_sentences()
    {
        Assert.Equal("Too many calculation requests, please slow down.", RatePolicies.Get(RatePolicies.QuoteCalculate).Detail);
        Assert.Equal("Too many requests, please slow down.", RatePolicies.Get(RatePolicies.CatalogRead).Detail);
    }

    [Fact]
    public void An_unknown_policy_is_an_error()
    {
        Assert.Throws<ArgumentException>(() => RatePolicies.Get("nope"));
    }

    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff", "2001:db8:1:2::")]
    public void A_bucket_key_is_the_ipv4_address_or_the_slash_64(string address, string key)
    {
        Assert.Equal(key, RatePolicies.PartitionKey(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData(0.2, "1")]
    [InlineData(1, "1")]
    [InlineData(1.01, "2")]
    [InlineData(59.5, "60")]
    [InlineData(900, "900")]
    public void Retry_after_is_whole_seconds_rounded_up_and_at_least_one(double seconds, string expected)
    {
        Assert.Equal(expected, RatePolicies.RetryAfterSeconds(TimeSpan.FromSeconds(seconds)));
    }
}
