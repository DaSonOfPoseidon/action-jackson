namespace ActionJackson.Core.Http;

// The trace id every problem document carries, in one place: the API writes it on every error, and the edge writes it on its own
// answers (the offline reads, the 503 and the 500), so the two kinds of answer have the same members.
public static class ProblemTrace
{
    public const string Member = "traceId";

    // The current activity's id when there is one, else the request's own identifier.
    public static string Id(string? activityId, string traceIdentifier) => activityId ?? traceIdentifier;
}
