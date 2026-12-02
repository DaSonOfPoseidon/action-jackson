using Microsoft.AspNetCore.Http.Features;

namespace ActionJackson.Api.Attachments;

public static class AttachmentBodyLimit
{
    // Lets this one request carry a body of `bytes` (a file and its multipart framing). The framework's limit stays what it is
    // for every other request. Nothing happens where the server has no such feature (a test server) or the limit can no longer
    // change because the body has started to be read; the endpoint counts the file's bytes itself either way.
    public static void Raise(HttpContext http, long bytes)
    {
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = bytes;
        }
    }
}
