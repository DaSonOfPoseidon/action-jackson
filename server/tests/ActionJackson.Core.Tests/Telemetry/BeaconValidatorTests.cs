using ActionJackson.Core.Telemetry;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Telemetry;

public class BeaconValidatorTests
{
    private static BeaconEventInput View(string? path = "/about", string? referrer = null) =>
        new("view", path, referrer, null, null, null, null, null);

    private static BeaconEventInput Vital(string? path = "/", string? metric = "LCP", double? value = 1200) =>
        new("vital", path, null, metric, value, null, null, null);

    private static BeaconEventInput Error(string? path = "/", string? name = "TypeError", string? message = "boom", string? stack = null) =>
        new("error", path, null, null, null, name, message, stack);

    private static (ValidationErrors Errors, BeaconEvents Events) Run(Site site, params BeaconEventInput?[] events) =>
        BeaconValidator.Validate(new BeaconInput([.. events]), site);

    [Fact]
    public void A_mixed_batch_is_split_by_kind()
    {
        var (errors, events) = Run(Site.Lan, View("/a"), Vital("/b", "CLS", 0.12345), Error("/c", "Error", "m", "s"));

        Assert.True(errors.IsValid);
        Assert.Equal(new BeaconView("/a", null), Assert.Single(events.Views));
        Assert.Equal(new BeaconVitalEvent("/b", "CLS", 0.123m), Assert.Single(events.Vitals));
        Assert.Equal(new BeaconErrorEvent("/c", "Error", "m", "s"), Assert.Single(events.Errors));
    }

    [Fact]
    public void A_missing_body_or_event_list_is_an_error()
    {
        Assert.Contains("events", BeaconValidator.Validate(null, Site.Lan).Errors.Keys);
        Assert.Contains("events", BeaconValidator.Validate(new BeaconInput(null), Site.Lan).Errors.Keys);
    }

    [Fact]
    public void Zero_events_is_an_error() => Assert.Contains("events", Run(Site.Lan).Errors.Keys);

    [Fact]
    public void Twenty_events_pass_and_twenty_one_do_not()
    {
        var twenty = Enumerable.Repeat(View(), 20).ToArray();
        Assert.True(Run(Site.Lan, twenty).Errors.IsValid);
        Assert.Contains("events", Run(Site.Lan, [.. twenty, View()]).Errors.Keys);
    }

    [Fact]
    public void A_null_event_is_an_error_at_its_index() =>
        Assert.Contains("events[1]", Run(Site.Lan, View(), null).Errors.Keys);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("View")]
    [InlineData("click")]
    public void An_unknown_type_is_an_error_at_its_index(string? type)
    {
        var input = View() with { Type = type };
        Assert.Contains("events[0].type", Run(Site.Lan, input).Errors.Keys);
    }

    [Theory]
    [InlineData("//evil")]
    [InlineData("/a?b")]
    [InlineData("/a#b")]
    [InlineData("a")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("/a\u0000b")]
    [InlineData("/a\nb")]
    [InlineData("/a\u007fb")]
    public void A_bad_path_is_an_error_for_every_kind(string? path)
    {
        Assert.Contains("events[0].path", Run(Site.Lan, View(path)).Errors.Keys);
        Assert.Contains("events[0].path", Run(Site.Lan, Vital(path)).Errors.Keys);
        Assert.Contains("events[0].path", Run(Site.Lan, Error(path)).Errors.Keys);
    }

    [Fact]
    public void A_path_with_a_lone_surrogate_is_an_error()
    {
        // Built at run time: an attribute argument cannot hold a lone surrogate.
        var path = "/a" + (char)0xD800;
        Assert.Contains("events[0].path", Run(Site.Lan, View(path)).Errors.Keys);
    }

    [Fact]
    public void A_path_of_512_characters_passes_and_513_does_not()
    {
        Assert.True(Run(Site.Lan, View("/" + new string('a', 511))).Errors.IsValid);
        Assert.Contains("events[0].path", Run(Site.Lan, View("/" + new string('a', 512))).Errors.Keys);
    }

    [Fact]
    public void The_root_path_passes() => Assert.True(Run(Site.Lan, View("/")).Errors.IsValid);

    [Theory]
    [InlineData("https://www.google.com/search?q=x", "www.google.com")]
    [InlineData("javascript:x", null)]
    [InlineData("https://lan.actionjacksoninstalls.com/", null)]
    [InlineData("https://car.actionjacksoninstalls.com/", "car.actionjacksoninstalls.com")]
    [InlineData("garbage", null)]
    public void A_view_keeps_only_the_referrers_host(string referrer, string? expected)
    {
        var (errors, events) = Run(Site.Lan, View("/", referrer));
        Assert.True(errors.IsValid);
        Assert.Equal(expected, Assert.Single(events.Views).ReferrerHost);
    }

    [Theory]
    [InlineData("lcp")]
    [InlineData("FID")]
    [InlineData(null)]
    [InlineData("")]
    public void A_bad_metric_is_an_error(string? metric) =>
        Assert.Contains("events[0].metric", Run(Site.Lan, Vital("/", metric)).Errors.Keys);

    [Theory]
    [InlineData(null)]
    [InlineData(-1.0)]
    [InlineData(600001.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_bad_value_is_an_error(double? value) =>
        Assert.Contains("events[0].value", Run(Site.Lan, Vital("/", "LCP", value)).Errors.Keys);

    [Fact]
    public void A_cls_over_one_hundred_is_an_error() =>
        Assert.Contains("events[0].value", Run(Site.Lan, Vital("/", "CLS", 100.5)).Errors.Keys);

    [Fact]
    public void An_error_without_a_name_is_an_error()
    {
        Assert.Contains("events[0].name", Run(Site.Lan, Error(name: null)).Errors.Keys);
        Assert.Contains("events[0].name", Run(Site.Lan, Error(name: "  ")).Errors.Keys);
        Assert.Contains("events[0].message", Run(Site.Lan, Error(message: null)).Errors.Keys);
    }

    [Fact]
    public void Long_error_text_is_cut_not_refused()
    {
        var (errors, events) = Run(Site.Lan, Error("/", new string('n', 300), new string('m', 900), new string('s', 9000)));

        Assert.True(errors.IsValid);
        var error = Assert.Single(events.Errors);
        Assert.Equal(100, error.Name.Length);
        Assert.Equal(500, error.Message.Length);
        Assert.Equal(4000, error.Stack.Length);
    }

    [Fact]
    public void Control_characters_are_removed_but_newline_and_tab_stay()
    {
        var (_, events) = Run(Site.Lan, Error("/", "Type\u0000Error", "a\u0001b\u007fc", "line1\nat\tx\r\u0000y"));

        var error = Assert.Single(events.Errors);
        Assert.Equal("TypeError", error.Name);
        Assert.Equal("abc", error.Message);
        Assert.Equal("line1\nat\txy", error.Stack);
    }

    [Fact]
    public void A_lone_surrogate_in_error_text_is_replaced_and_a_pair_is_kept_whole_by_the_cut()
    {
        var (_, events) = Run(Site.Lan, Error("/", "N\ud800", new string('a', 499) + "😀", null));

        var error = Assert.Single(events.Errors);
        Assert.Equal("N�", error.Name);
        Assert.Equal(499, error.Message.Length);
        Assert.Equal(string.Empty, error.Stack);
    }

    [Fact]
    public void Every_bad_event_is_reported_by_its_own_index()
    {
        var (errors, _) = Run(Site.Lan, View(), View("x"), Vital("/", "bad"), Error(name: null));

        Assert.Equal(
            ["events[1].path", "events[2].metric", "events[3].name"],
            errors.Keys.Order(StringComparer.Ordinal).ToArray());
    }
}
