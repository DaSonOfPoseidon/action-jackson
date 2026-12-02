using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Attachments;

// The object store behind the attachments: Garage (S3 API), never published, reached over the compose network.
// Optional like SMTP: with no value set at all the attachment endpoints answer 503 "File storage is not set up." and the
// rest of the API works; with any value set, all five are required.
public sealed class S3Options
{
    public const string Section = "S3";

    public string? ServiceUrl { get; set; }

    public string? Region { get; set; }

    public string? Bucket { get; set; }

    // Garage wants /bucket/key addresses, not bucket.host.
    public bool ForcePathStyle { get; set; } = true;

    public string? AccessKeyId { get; set; }

    // A secret. It lives only in the environment (S3__SecretAccessKey), has no default, and is never logged or stored.
    public string? SecretAccessKey { get; set; }

    // Any of the five set: the store is meant to be on.
    public bool Enabled =>
        !string.IsNullOrWhiteSpace(ServiceUrl)
        || !string.IsNullOrWhiteSpace(Region)
        || !string.IsNullOrWhiteSpace(Bucket)
        || !string.IsNullOrWhiteSpace(AccessKeyId)
        || !string.IsNullOrWhiteSpace(SecretAccessKey);
}

// Startup validation. A message names the setting, never its value: the secret in particular is never echoed.
internal sealed class S3OptionsValidator : IValidateOptions<S3Options>
{
    public ValidateOptionsResult Validate(string? name, S3Options options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        Require(failures, options.ServiceUrl, "ServiceUrl");
        Require(failures, options.Region, "Region");
        Require(failures, options.Bucket, "Bucket");
        Require(failures, options.AccessKeyId, "AccessKeyId");
        Require(failures, options.SecretAccessKey, "SecretAccessKey");

        if (!string.IsNullOrWhiteSpace(options.ServiceUrl)
            && !(Uri.TryCreate(options.ServiceUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"))
        {
            failures.Add("S3:ServiceUrl must be an absolute http or https address.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Require(List<string> failures, string? value, string setting)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add($"S3:{setting} is required when any S3 setting is set (environment variable S3__{setting}).");
        }
    }
}
