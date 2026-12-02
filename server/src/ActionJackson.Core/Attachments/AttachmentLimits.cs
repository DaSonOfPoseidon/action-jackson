namespace ActionJackson.Core.Attachments;

// The limits of an attached file. They live once, here: the API counts the bytes it reads against MaxBytes, and the
// edge raises its own body limit to MaxRequestBytes for exactly the upload path.
public static class AttachmentLimits
{
    // 50 MiB per file.
    public const long MaxBytes = 50L * 1024 * 1024;

    // The room the multipart framing (boundaries, part headers) may take on top of the file.
    public const long FramingBytes = 64L * 1024;

    // What a request carrying one file may weigh.
    public const long MaxRequestBytes = MaxBytes + FramingBytes;

    // Live attachments (not removed) one quote, invoice or appointment may have.
    public const int MaxPerOwner = 20;

    // The length of a stored file name.
    public const int MaxNameLength = 255;

    // Whether a file of this many bytes is allowed (the count of bytes actually read, never a declared length).
    public static bool IsWithin(long bytes) => bytes >= 0 && bytes <= MaxBytes;
}
