using System.Globalization;
using System.Text;

namespace ActionJackson.Api.Attachments;

// What the API enforces on its own size limit: the bytes it reads are counted against this, never a declared length. The
// real value is Core's (AttachmentLimits.MaxBytes); a test host replaces it with a small one.
public sealed record AttachmentSettings(long MaxBytes);

// The answer to a download: the stored bytes, always as an attachment (never inline, whatever the type), with headers that keep
// a browser from sniffing, running or caching the file.
internal sealed class AttachmentDownloadResult(AttachmentObject found, string contentType, string fileName) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        await using (found)
        {
            var response = httpContext.Response;
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = contentType;
            response.ContentLength = found.Length;
            response.Headers.ContentDisposition = Disposition(fileName);
            response.Headers.XContentTypeOptions = "nosniff";
            response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            response.Headers.CacheControl = "private, no-store";
            await found.Content.CopyToAsync(response.Body, httpContext.RequestAborted);
        }
    }

    // `attachment; filename="<ascii>"; filename*=UTF-8''<percent-encoded>` (RFC 6266, RFC 5987). The ASCII form is for the
    // clients that ignore filename*: any character that could end the quoted string, start a parameter or an escape, or that is
    // not printable ASCII is an underscore there. The encoded form carries the real name.
    internal static string Disposition(string fileName)
    {
        var ascii = new StringBuilder(fileName.Length);
        foreach (var c in fileName)
        {
            ascii.Append(c is >= ' ' and <= '~' && c is not ('"' or '\\' or ';' or '%') ? c : '_');
        }

        var encoded = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(fileName))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~'))
            {
                encoded.Append(c);
            }
            else
            {
                encoded.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{encoded}";
    }
}
