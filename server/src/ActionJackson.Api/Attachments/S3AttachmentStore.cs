using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace ActionJackson.Api.Attachments;

// The attachments in an S3 bucket (Garage). Path style, signed for the configured region, and checksums only where the
// protocol requires them: the SDK's default trailing checksums are refused by Garage.
public sealed class S3AttachmentStore : IAttachmentStore, IDisposable
{
    private readonly AmazonS3Client client;
    private readonly string bucket;

    public S3AttachmentStore(S3Options options)
    {
        bucket = options.Bucket!;
        var config = new AmazonS3Config
        {
            ServiceURL = options.ServiceUrl,
            ForcePathStyle = options.ForcePathStyle,
            AuthenticationRegion = options.Region,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            // The deadlines below are the bound of a call; the client's own are only a ceiling above them.
            MaxErrorRetry = 1,
            Timeout = TimeSpan.FromMinutes(15),
        };
        client = new AmazonS3Client(new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey), config);
    }

    public bool IsConfigured => true;

    // The longest a put of one file (50 MiB over the compose network) may take, and the longest the other calls may take to
    // answer. Each is enforced here with a deadline of its own, never assumed from a library's per-step timeouts.
    internal TimeSpan PutDeadline { get; set; } = TimeSpan.FromMinutes(5);

    internal TimeSpan CallDeadline { get; set; } = TimeSpan.FromSeconds(30);

    public async Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken)
    {
        content.Position = 0;
        var request = new PutObjectRequest
        {
            BucketName = bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
        };
        request.Headers.ContentLength = length;
        await Run(PutDeadline, cancellationToken, token => client.PutObjectAsync(request, token));
    }

    public async Task<AttachmentObject?> GetAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var response = await Run(
                CallDeadline,
                cancellationToken,
                token => client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key }, token));
            return new AttachmentObject(response.ResponseStream, response.ContentLength, response);
        }
        catch (AmazonS3Exception error) when (error.ErrorCode == "NoSuchKey")
        {
            return null;
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        Run(CallDeadline, cancellationToken, token => client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key }, token));

    public void Dispose() => client.Dispose();

    // One call under its own deadline. The caller's cancellation stays a cancellation; everything else that goes wrong with
    // the store (refused, down, timed out, a wrong key or bucket) is StorageUnavailableException, except NoSuchKey, which
    // is left for GetAsync to read as "no such object".
    private static async Task<T> Run<T>(TimeSpan deadline, CancellationToken cancellationToken, Func<CancellationToken, Task<T>> call)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(deadline);
        try
        {
            return await call(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageUnavailableException("File storage did not answer in time.");
        }
        catch (AmazonS3Exception error) when (error.ErrorCode == "NoSuchKey")
        {
            throw;
        }
        catch (Exception error) when (error is AmazonServiceException or AmazonClientException or HttpRequestException or IOException)
        {
            // The message of an SDK exception can carry the address; it stays in the inner exception, for the log.
            throw new StorageUnavailableException("File storage is not available right now.", error);
        }
    }
}
