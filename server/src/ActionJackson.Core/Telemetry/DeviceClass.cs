namespace ActionJackson.Core.Telemetry;

// What kind of device sent a beacon, worked out from the User-Agent header on the server. The header itself is
// never stored for a page view or a web vital (invariant 1: it is client input, and a raw user agent is a
// fingerprint). The answer is one of five fixed words, so the number of values is bounded.
public static class DeviceClass
{
    public const string Bot = "bot";
    public const string Mobile = "mobile";
    public const string Tablet = "tablet";
    public const string Desktop = "desktop";
    public const string Other = "other";

    // Only the head of a header is read: a megabyte of text must not cost a megabyte of scanning.
    private const int MaxScanned = 512;

    // Crawlers, headless browsers, audits and command-line clients. Their traffic is not a visitor's, so it is dropped.
    private static readonly string[] BotMarkers =
    [
        "bot", "crawl", "spider", "slurp", "headless", "lighthouse", "pagespeed", "facebookexternalhit",
        "mediapartners", "preview", "curl/", "wget", "python", "go-http-client", "java/", "libwww", "httpclient",
        "monitor", "uptime", "scrapy", "phantomjs",
    ];

    private static readonly string[] TabletMarkers = ["ipad", "tablet", "kindle", "silk/", "playbook", "nexus 7", "nexus 9"];

    private static readonly string[] MobileMarkers =
    [
        "iphone", "ipod", "windows phone", "mobile", "opera mini", "blackberry", "iemobile",
    ];

    private static readonly string[] DesktopMarkers = ["windows nt", "macintosh", "x11", "cros", "linux", "freebsd"];

    public static string Of(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return Other;
        }

        var text = (userAgent.Length > MaxScanned ? userAgent[..MaxScanned] : userAgent).ToLowerInvariant();
        if (Has(text, BotMarkers))
        {
            return Bot;
        }

        if (Has(text, TabletMarkers))
        {
            return Tablet;
        }

        // An Android phone says "Mobile", an Android tablet does not.
        if (text.Contains("android", StringComparison.Ordinal))
        {
            return text.Contains("mobile", StringComparison.Ordinal) ? Mobile : Tablet;
        }

        if (Has(text, MobileMarkers))
        {
            return Mobile;
        }

        return Has(text, DesktopMarkers) ? Desktop : Other;
    }

    private static bool Has(string text, string[] markers)
    {
        foreach (var marker in markers)
        {
            if (text.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
