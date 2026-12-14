using ActionJackson.Edge.Platform;
using Microsoft.Extensions.Configuration;

namespace ActionJackson.Edge.Tests;

public sealed class EdgeSettingsTests : IDisposable
{
    private static readonly string GoodKey = new('k', 32);

    private readonly DataDir data = new();

    public void Dispose() => data.Dispose();

    private static IConfiguration Config(params (string Name, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.GroupBy(v => v.Name).ToDictionary(g => g.Key, g => g.Last().Value))
            .Build();

    private EdgeSettings Load(string? key = null, string? apiUrl = "http://192.168.1.195:8110", params (string, string?)[] more)
    {
        var values = new List<(string, string?)> { ("Edge:Key", key ?? GoodKey), ("Edge:ApiUrl", apiUrl), ("Edge:DataDir", data.Path) };
        values.AddRange(more);
        return EdgeSettings.Load(Config([.. values]));
    }

    [Fact]
    public void A_valid_configuration_loads_with_the_defaults()
    {
        var settings = Load();

        Assert.Equal(GoodKey, settings.Key);
        Assert.Equal("http://192.168.1.195:8110", settings.ApiUrl);
        Assert.Equal("/app/sites", settings.WebRoot);
        Assert.Equal("https", settings.PublicScheme);
        Assert.Equal(8081, settings.TunnelPort);
        Assert.Equal(TimeSpan.FromSeconds(3), settings.ApiConnectTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.ApiActivityTimeout);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.SnapshotInterval);
        Assert.Equal(8L * 1024 * 1024, settings.SnapshotMaxBytes);
        Assert.Equal(TimeSpan.FromDays(7), settings.SnapshotMaxAge);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.HealthInterval);
    }

    [Fact]
    public void The_data_folder_defaults_to_the_one_the_compose_volume_mounts()
    {
        // The default folder does not exist here, which is the failure to name.
        var failure = Assert.Throws<InvalidOperationException>(() => EdgeSettings.Load(Config(("Edge:Key", GoodKey), ("Edge:ApiUrl", "http://a:1"))));

        Assert.Contains("Edge:DataDir", failure.Message);
        Assert.Contains("/app/data", failure.Message);
    }

    [Fact]
    public void The_offline_settings_can_be_set_within_their_ranges()
    {
        var settings = Load(
            more:
            [
                ("Edge:SnapshotInterval", "00:01:00"),
                ("Edge:SnapshotMaxBytes", "65536"),
                ("Edge:SnapshotMaxAge", "30.00:00:00"),
                ("Edge:HealthInterval", "00:00:02"),
            ]);

        Assert.Equal(TimeSpan.FromMinutes(1), settings.SnapshotInterval);
        Assert.Equal(65536, settings.SnapshotMaxBytes);
        Assert.Equal(TimeSpan.FromDays(30), settings.SnapshotMaxAge);
        Assert.Equal(TimeSpan.FromSeconds(2), settings.HealthInterval);
        Assert.Equal(data.Path, settings.DataDir);
        Load(more: [("Edge:SnapshotInterval", "01:00:00"), ("Edge:SnapshotMaxBytes", "67108864"), ("Edge:SnapshotMaxAge", "01:00:00"), ("Edge:HealthInterval", "00:05:00")]);
    }

    [Theory]
    [InlineData("Edge:SnapshotInterval", "00:00:59")]
    [InlineData("Edge:SnapshotInterval", "01:00:01")]
    [InlineData("Edge:SnapshotInterval", "0")]
    [InlineData("Edge:SnapshotInterval", "soon")]
    [InlineData("Edge:SnapshotMaxBytes", "65535")]
    [InlineData("Edge:SnapshotMaxBytes", "67108865")]
    [InlineData("Edge:SnapshotMaxBytes", "-1")]
    [InlineData("Edge:SnapshotMaxBytes", "8MiB")]
    [InlineData("Edge:SnapshotMaxAge", "00:59:59")]
    [InlineData("Edge:SnapshotMaxAge", "30.00:00:01")]
    [InlineData("Edge:HealthInterval", "00:00:01")]
    [InlineData("Edge:HealthInterval", "00:05:01")]
    [InlineData("Edge:HealthInterval", "-00:00:10")]
    public void An_offline_setting_outside_its_range_stops_startup_naming_it(string name, string value)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Load(more: [(name, value)]));

        Assert.Contains(name, failure.Message);
    }

    [Fact]
    public void A_data_folder_that_is_missing_or_not_a_folder_stops_startup_naming_the_setting()
    {
        var file = Path.Combine(data.Path, "a-file");
        File.WriteAllText(file, "x");

        foreach (var bad in new[] { Path.Combine(data.Path, "missing"), file, "" })
        {
            var failure = Assert.Throws<InvalidOperationException>(() => Load(more: [("Edge:DataDir", bad)]));

            Assert.Contains("Edge:DataDir", failure.Message);
        }
    }

    [Fact]
    public void A_data_folder_the_edge_cannot_write_to_stops_startup_naming_the_setting()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            // A superuser can write anywhere: the check is the same code, and this case needs an ordinary user.
            return;
        }

        var readOnly = Path.Combine(data.Path, "ro");
        Directory.CreateDirectory(readOnly);
        File.SetUnixFileMode(readOnly, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var failure = Assert.Throws<InvalidOperationException>(() => Load(more: [("Edge:DataDir", readOnly)]));

        Assert.Contains("Edge:DataDir", failure.Message);
        File.SetUnixFileMode(readOnly, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void Loading_the_settings_leaves_no_file_behind_in_the_data_folder()
    {
        Load();

        Assert.Empty(Directory.GetFileSystemEntries(data.Path));
    }

    [Fact]
    public void Everything_can_be_set()
    {
        var settings = Load(
            more:
            [
                ("Edge:WebRoot", "/srv/sites"),
                ("Edge:PublicScheme", "http"),
                ("Edge:TunnelPort", "9000"),
                ("Edge:ApiConnectTimeout", "00:00:01"),
                ("Edge:ApiActivityTimeout", "00:00:00.5"),
            ]);

        Assert.Equal("/srv/sites", settings.WebRoot);
        Assert.Equal("http", settings.PublicScheme);
        Assert.Equal(9000, settings.TunnelPort);
        Assert.Equal(TimeSpan.FromSeconds(1), settings.ApiConnectTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(500), settings.ApiActivityTimeout);
    }

    [Fact]
    public void A_trailing_slash_on_the_api_url_is_dropped()
    {
        Assert.Equal("http://192.168.1.195:8110", Load(apiUrl: "http://192.168.1.195:8110/").ApiUrl);
        Assert.Equal("https://api.example.com", Load(apiUrl: "https://api.example.com").ApiUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0123456789abcdef0123456789abcde")]
    public void A_missing_or_short_key_stops_startup(string? key)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => EdgeSettings.Load(Config(("Edge:Key", key), ("Edge:ApiUrl", "http://a:1"))));

        Assert.Contains("Edge:Key", failure.Message);
    }

    [Fact]
    public void A_32_character_key_is_enough()
    {
        Assert.Equal(32, Load(key: "0123456789abcdef0123456789abcdef").Key.Length);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef x")]
    [InlineData("0123456789abcdef0123456789abcde\n")]
    [InlineData("0123456789abcdef0123456789abcdé!")]
    [InlineData(" 0123456789abcdef0123456789abcdef")]
    public void A_key_that_cannot_be_a_header_value_stops_startup(string key)
    {
        Assert.Throws<InvalidOperationException>(() => Load(key));
    }

    [Fact]
    public void The_key_is_never_in_an_error_message()
    {
        var secret = "s3cr3t-" + new string('x', 30);

        var failure = Assert.Throws<InvalidOperationException>(() => Load(secret, "not a url"));

        Assert.DoesNotContain(secret, failure.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("192.168.1.195:8110")]
    [InlineData("/relative/path")]
    [InlineData("api.example.com")]
    [InlineData("ftp://192.168.1.195")]
    [InlineData("http://user:pass@192.168.1.195:8110")]
    [InlineData("http://192.168.1.195:8110/path")]
    [InlineData("http://192.168.1.195:8110?x=1")]
    [InlineData("http://192.168.1.195:8110#frag")]
    public void A_missing_or_non_absolute_api_url_stops_startup(string? url)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Load(apiUrl: url));

        Assert.Contains("Edge:ApiUrl", failure.Message);
    }

    [Theory]
    [InlineData("Edge:PublicScheme", "ftp")]
    [InlineData("Edge:PublicScheme", "")]
    [InlineData("Edge:TunnelPort", "0")]
    [InlineData("Edge:TunnelPort", "70000")]
    [InlineData("Edge:TunnelPort", "abc")]
    [InlineData("Edge:ApiConnectTimeout", "00:00:00")]
    [InlineData("Edge:ApiConnectTimeout", "-00:00:01")]
    [InlineData("Edge:ApiActivityTimeout", "0")]
    [InlineData("Edge:WebRoot", "")]
    public void An_invalid_setting_stops_startup(string name, string value)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Load(more: [(name, value)]));

        Assert.Contains(name, failure.Message);
    }

    [Theory]
    [InlineData(null, null, 8080, 8081)]
    [InlineData("9000", "9001", 9000, 9001)]
    [InlineData("8080", null, 8080, 8081)]
    public void The_listen_ports_default_to_8080_and_8081(string? http, string? tunnel, int expectedHttp, int expectedTunnel)
    {
        var ports = EdgePorts.Parse(http, tunnel);

        Assert.Equal(expectedHttp, ports.Http);
        Assert.Equal(expectedTunnel, ports.Tunnel);
    }

    [Theory]
    [InlineData("8080", "8080")]
    [InlineData("0", "8081")]
    [InlineData("abc", "8081")]
    [InlineData("8080", "99999")]
    [InlineData("8080", "")]
    public void Bad_or_equal_listen_ports_stop_startup(string http, string tunnel)
    {
        Assert.Throws<InvalidOperationException>(() => EdgePorts.Parse(http, tunnel));
    }
}
