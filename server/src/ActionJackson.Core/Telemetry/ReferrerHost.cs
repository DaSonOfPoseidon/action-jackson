namespace ActionJackson.Core.Telemetry;

// The one part of a referrer that is stored: its host. A full referrer URL can carry a path, a query and credentials.
public static class ReferrerHost
{
    // A longer text is not a referrer a browser sent (the header is cut far below this), and parsing it costs.
    private const int MaxReferrerLength = 2048;
    private const int MaxHostLength = 253;

    // The lower-case host of an http or https address, or null: for no referrer, one that does not parse, another
    // scheme (javascript:, data:, ftp:, an app), and a host of this site itself. Another site's host is kept: a
    // visitor who came from the main hub to lan did come from somewhere.
    public static string? Of(string? referrer, Site site)
    {
        if (string.IsNullOrWhiteSpace(referrer) || referrer.Length > MaxReferrerLength)
        {
            return null;
        }

        if (!Uri.TryCreate(referrer.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        // IdnHost is the ASCII (punycode) form, so a unicode host has one bounded spelling.
        var host = uri.IdnHost.ToLowerInvariant();
        if (host.Length == 0 || host.Length > MaxHostLength || SiteHosts.Of(site).Contains(host))
        {
            return null;
        }

        return host;
    }
}
