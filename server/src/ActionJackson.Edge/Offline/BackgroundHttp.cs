using ActionJackson.Edge.Platform;

namespace ActionJackson.Edge.Offline;

// The HttpClient of the edge's own requests to the API (the snapshot fetch and the health probe), as opposed to the proxy's forwarded
// ones. It has the proxy's connect timeout, no proxy, redirects, cookies or decompression, and a total timeout of its own.
internal static class BackgroundHttp
{
    public static HttpClient Create(EdgeSettings settings, TimeSpan timeout) =>
        new(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            UseCookies = false,
            ConnectTimeout = settings.ApiConnectTimeout,
        })
        {
            Timeout = timeout,
        };
}
