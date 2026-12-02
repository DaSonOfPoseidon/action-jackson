using System.Text.Json;

namespace ActionJackson.Core.Telemetry;

// The host names of each public site, read from contracts/sites.json (embedded here; the edge and the Angular apps
// read the same file). A referrer from one of a site's own hosts is not a referrer, so it is never stored.
public static class SiteHosts
{
    private const string ResourceName = "ActionJackson.Core.sites.json";

    private static readonly Lazy<IReadOnlyDictionary<Site, IReadOnlySet<string>>> Loaded = new(Load);

    // Production and .localhost hosts of the site, and the hosts that redirect to them (www), lower case.
    public static IReadOnlySet<string> Of(Site site) => Loaded.Value[site];

    private static Dictionary<Site, IReadOnlySet<string>> Load()
    {
        using var stream = typeof(SiteHosts).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        var redirects = new List<(string From, string To)>();
        if (root.TryGetProperty("hostRedirects", out var hostRedirects))
        {
            foreach (var redirect in hostRedirects.EnumerateArray())
            {
                redirects.Add((Lower(redirect, "from"), Lower(redirect, "to")));
            }
        }

        var result = new Dictionary<Site, IReadOnlySet<string>>();
        foreach (var site in Enum.GetValues<Site>())
        {
            var hosts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in root.GetProperty("sites").EnumerateArray())
            {
                if (!string.Equals(entry.GetProperty("key").GetString(), site.Schema(), StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var host in entry.GetProperty("hosts").EnumerateArray())
                {
                    hosts.Add(host.GetString()!.ToLowerInvariant());
                }
            }

            foreach (var (from, to) in redirects)
            {
                if (hosts.Contains(to))
                {
                    hosts.Add(from);
                }
            }

            if (hosts.Count == 0)
            {
                throw new InvalidOperationException($"sites.json has no hosts for the site '{site.Schema()}'.");
            }

            result[site] = hosts;
        }

        return result;
    }

    private static string Lower(JsonElement element, string name) => element.GetProperty(name).GetString()!.ToLowerInvariant();
}
