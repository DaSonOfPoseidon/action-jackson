namespace ActionJackson.Api.Attachments;

// The object store failed or cannot be reached (down, refused, timed out, a wrong key or bucket): the endpoint answers 503.
// A missing object is not this: GetAsync answers null for it.
public sealed class StorageUnavailableException : Exception
{
    public StorageUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

// An object being read: its bytes as a stream and their length. Disposing it ends the read and releases the connection.
public sealed class AttachmentObject(Stream content, long length, IDisposable? owner = null) : IAsyncDisposable
{
    public Stream Content { get; } = content;

    public long Length { get; } = length;

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync();
        owner?.Dispose();
    }
}

// Where the attached files' bytes live. The key is never a file name (the caller builds it from the site, the owner type
// and the attachment id).
public interface IAttachmentStore
{
    // False when no S3 setting is given: the attachment endpoints answer 503 before they touch anything.
    bool IsConfigured { get; }

    // Stores the stream's whole content, which must be seekable and `length` bytes long.
    Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken);

    // The object, or null when there is none under that key.
    Task<AttachmentObject?> GetAsync(string key, CancellationToken cancellationToken);

    // Removes the object. A key with no object is not an error.
    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

// The store when no S3 setting is given.
public sealed class DisabledAttachmentStore : IAttachmentStore
{
    public bool IsConfigured => false;

    public Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken) =>
        throw new StorageUnavailableException("File storage is not set up.");

    public Task<AttachmentObject?> GetAsync(string key, CancellationToken cancellationToken) =>
        throw new StorageUnavailableException("File storage is not set up.");

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        throw new StorageUnavailableException("File storage is not set up.");
}
