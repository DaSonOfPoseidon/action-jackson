namespace ActionJackson.Api.Admin;

// Endpoint metadata: the admin's cookie authentication never runs for this endpoint (UseAdminAuth). Cookie
// authentication is not free for a request that carries the admin cookie: it renews a sliding session and answers
// with a new Set-Cookie, deletes a stale cookie the same way, and reads the account from the database to check the
// security stamp. A public endpoint that promises no cookie and no extra work (the telemetry beacon) carries this.
public sealed class NoCookieAuthentication
{
    public static readonly NoCookieAuthentication Instance = new();

    private NoCookieAuthentication()
    {
    }

    public static bool AppliesTo(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<NoCookieAuthentication>() is not null;
}
