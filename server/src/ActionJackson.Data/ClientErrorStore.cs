using ActionJackson.Core;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data;

// Writes core.client_errors, the errors browsers report: one row per (source, fingerprint), with a count. It is the
// browser's twin of ServerErrorStore.
public static class ClientErrorStore
{
    public const int MaxType = 512;
    public const int MaxMessage = 2000;
    public const int MaxStack = 16000;
    public const int MaxUrl = 2048;
    public const int MaxUserAgent = 512;

    // Inserts the error, or when (source, fingerprint) exists, counts it again and keeps the latest sample
    // (message, stack, url, user agent). first_seen keeps the first; last_seen only moves forward. One statement, so
    // concurrent reports cannot lose a count. The values are parameters; they are cut to their limits first.
    public static async Task UpsertAsync(CoreDbContext db, ClientError error, CancellationToken cancellationToken)
    {
        var source = error.Source.ToString();
        var site = error.Site?.Schema();
        var fingerprint = ServerErrorStore.Clean(error.Fingerprint, 128)!;
        var type = ServerErrorStore.Clean(error.Type, MaxType)!;
        var message = ServerErrorStore.Clean(error.Message, MaxMessage)!;
        var stack = ServerErrorStore.Clean(error.Stack, MaxStack)!;
        var url = ServerErrorStore.Clean(error.Url, MaxUrl)!;
        var userAgent = ServerErrorStore.Clean(error.UserAgent, MaxUserAgent);
        var count = error.Count;
        var firstSeen = error.FirstSeen.ToUniversalTime();
        var lastSeen = error.LastSeen.ToUniversalTime();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO core.client_errors
                (source, site, fingerprint, type, message, stack, user_agent, url, count, first_seen, last_seen)
            VALUES
                ({source}, {site}, {fingerprint}, {type}, {message}, {stack}, {userAgent}, {url}, {count}, {firstSeen}, {lastSeen})
            ON CONFLICT (source, fingerprint) DO UPDATE SET
                count = client_errors.count + 1,
                last_seen = GREATEST(client_errors.last_seen, excluded.last_seen),
                message = excluded.message,
                stack = excluded.stack,
                url = excluded.url,
                user_agent = excluded.user_agent
            """,
            cancellationToken);
    }
}
