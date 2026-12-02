namespace ActionJackson.Core;

// The four public sites. Each one owns a Postgres schema of the same name, lowercased.
public enum Site
{
    Main,
    Lan,
    Car,
    Dev,
}

public static class SiteExtensions
{
    // The Postgres schema that holds this site's tables.
    public static string Schema(this Site site) => site switch
    {
        Site.Main => "main",
        Site.Lan => "lan",
        Site.Car => "car",
        Site.Dev => "dev",
        _ => throw new ArgumentOutOfRangeException(nameof(site), site, "unknown site"),
    };
}

public static class BusinessSites
{
    // The sites that take bookings, quotes and invoices. Each has its own BusinessDbContext.
    public static readonly IReadOnlyList<Site> All = [Site.Lan, Site.Car];

    // Exactly the schema name of a business site ("lan", "car"): no other case, no padding, no number, no other site.
    public static bool TryParse(string? text, out Site site)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.Schema(), text, StringComparison.Ordinal))
            {
                site = candidate;
                return true;
            }
        }

        site = default;
        return false;
    }
}

public static class PublicSites
{
    // Exactly the schema name of a public site ("main", "lan", "car", "dev"): no other case, no padding, no other
    // site ("admin" is not one). The route value of a telemetry beacon is checked with this.
    public static bool TryParse(string? text, out Site site)
    {
        foreach (var candidate in Enum.GetValues<Site>())
        {
            if (string.Equals(candidate.Schema(), text, StringComparison.Ordinal))
            {
                site = candidate;
                return true;
            }
        }

        site = default;
        return false;
    }
}
