using ActionJackson.Api.Attachments;

namespace ActionJackson.Api.Tests.Attachments;

// The throwaway Garage of scripts/test-s3.sh (TEST_S3_*): locally the storage tests skip without it; in CI (CI=true) a
// missing one fails them, so nothing is silently skipped there. The key is random and made with the container.
public static class S3Environment
{
    public static string? ServiceUrl { get; } = Environment.GetEnvironmentVariable("TEST_S3_SERVICE_URL");

    public static bool CanSkip => ServiceUrl is null && Environment.GetEnvironmentVariable("CI") != "true";

    public static S3Options Options()
    {
        if (ServiceUrl is null)
        {
            throw new InvalidOperationException("TEST_S3_SERVICE_URL is not set (scripts/test-s3.sh up), and CI must have a Garage");
        }

        return new S3Options
        {
            ServiceUrl = ServiceUrl,
            Region = Required("TEST_S3_REGION"),
            Bucket = Required("TEST_S3_BUCKET"),
            AccessKeyId = Required("TEST_S3_ACCESS_KEY_ID"),
            SecretAccessKey = Required("TEST_S3_SECRET_ACCESS_KEY"),
        };
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"{name} is not set");
}

public sealed class S3FactAttribute : FactAttribute
{
    public S3FactAttribute()
    {
        if (S3Environment.CanSkip)
        {
            Skip = "TEST_S3_SERVICE_URL is not set (scripts/test-s3.sh up)";
        }
    }
}
