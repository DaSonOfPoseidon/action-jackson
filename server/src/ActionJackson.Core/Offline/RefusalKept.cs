namespace ActionJackson.Core.Offline;

// The header the API sets on the answer to a trusted replay (X-Edge-Replay with the edge's key) whose 4xx it has kept in the site's
// offline_refusals table. The edge deletes a queued request only on a 2xx or on a 4xx carrying it: a 4xx without it was not saved, and
// the request stays queued. Set on nothing else (not an ordinary request, a 2xx or a 5xx, and not when saving the row failed).
public static class RefusalKept
{
    public const string Header = "X-Refusal-Kept";
    public const string Value = "true";
}
