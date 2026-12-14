using System.Net;
using ActionJackson.Core.Http;
using ActionJackson.Edge.Offline;
using ActionJackson.Edge.Platform;
using Microsoft.AspNetCore.Mvc;
using Yarp.ReverseProxy.Forwarder;

namespace ActionJackson.Edge.Proxy;

// Forwards /api and /api/* to the PC's API (YARP's forwarder). The edge is the API's trust boundary (invariant 1):
// every edge or forwarding header a client sent is dropped, and the edge sets its own X-Edge-Key and X-Client-IP.
//
// While the API is down, five public reads (OfflineReads) are answered from the snapshot instead of a 503, when there is a snapshot that
// is not too old: when the breaker (ApiHealth) says Down, or when the forward of one of them fails before the response starts. Every
// other request, and one of the five with no usable snapshot, gets the 503 it always had. The proxy also asks the refresher for a fresh
// snapshot after a forwarded write the API answered with a 2xx.
internal sealed class ApiProxy : IDisposable
{
    private readonly IHttpForwarder forwarder;
    private readonly EdgeSettings settings;
    private readonly SnapshotStore store;
    private readonly ApiHealth health;
    private readonly SnapshotRefresher refresher;
    private readonly OfflineReads offline;
    private readonly ILogger<ApiProxy> logger;
    private readonly HttpMessageInvoker client;
    private readonly ForwarderRequestConfig requestConfig;
    private readonly EdgeTransformer transformer;

    public ApiProxy(
        IHttpForwarder forwarder,
        EdgeSettings settings,
        SnapshotStore store,
        ApiHealth health,
        SnapshotRefresher refresher,
        OfflineReads offline,
        ILogger<ApiProxy> logger)
    {
        this.forwarder = forwarder;
        this.settings = settings;
        this.store = store;
        this.health = health;
        this.refresher = refresher;
        this.offline = offline;
        this.logger = logger;
        client = new HttpMessageInvoker(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            ConnectTimeout = settings.ApiConnectTimeout,
        });
        requestConfig = new ForwarderRequestConfig { ActivityTimeout = settings.ApiActivityTimeout };
        transformer = new EdgeTransformer(settings);
    }

    public async Task HandleAsync(HttpContext context)
    {
        var read = OfflineReads.Match(context.Request);
        ReadOnlyMemory<byte> body = default;
        if (read is { } needsBody && offline.NeedsBody(needsBody))
        {
            // A price check carries a small JSON body. It is read first (at most 32 KB and one byte) so that it can still be forwarded,
            // whole, and still answered from the snapshot when the forward fails.
            try
            {
                body = await BufferBodyAsync(context);
            }
            catch (Exception e) when (e is IOException or BadHttpRequestException or OperationCanceledException)
            {
                // What Kestrel itself would answer for a body it refuses (a 413 over its limit, a 408 for a slow one), else a 400.
                context.Response.StatusCode = (e as BadHttpRequestException)?.StatusCode ?? StatusCodes.Status400BadRequest;
                return;
            }
        }

        if (read is { } known && health.IsDown && store.Usable() is { } held)
        {
            await offline.AnswerAsync(context, known, held, body);
            return;
        }

        var error = await forwarder.SendAsync(context, settings.ApiUrl, client, requestConfig, transformer);
        if (error == ForwarderError.None)
        {
            // The API answered a write: the snapshot may be stale now, so fetch a fresh one soon (coalesced by the refresher).
            if (context.Response.StatusCode is >= 200 and < 300 && OfflineReads.ChangesData(context.Request))
            {
                refresher.RequestRefresh();
            }

            return;
        }

        // The error feature's exception can name the API's address; only its type is logged, and never a header.
        var feature = context.Features.Get<IForwarderErrorFeature>();
        logger.LogWarning("The API did not answer ({Error}, {Exception}).", error, feature?.Exception?.GetType().Name ?? "none");

        // A connection that could not be made (refused, no route, an address that does not resolve): the breaker is Down now, without
        // waiting for its probe. Nothing else is taken for it: a request that failed for what the client sent (a header the outgoing
        // request refuses), a reset, or one that timed out while the API was working on it says nothing about the API for the next
        // visitor, and a connect that timed out is left to the probe (at most Edge:HealthInterval).
        if (error == ForwarderError.Request && CouldNotConnect(feature?.Exception))
        {
            health.MarkDown();
        }

        // Every failure before the response started is one stable answer for the forms (unit 13/21 build on it).
        // YARP's own 502 and 504 are never relayed. A response already on its way cannot be replaced.
        if (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            if (read is { } fallback && ApiDidNotAnswer(error, feature?.Exception) && store.Usable() is { } snapshot)
            {
                await offline.AnswerAsync(context, fallback, snapshot, body);
                return;
            }

            await WriteOfflineAsync(context);
        }
    }

    // The forward failed because the API could not be reached or did not answer in time (a connection that could not be made, a connect
    // timeout, or the activity timeout), which the snapshot may stand in for. A failure caused by what the client sent (a header the
    // outgoing request refuses), a reset or anything after the response started says nothing about the API: the API may be up, and a
    // visitor who could get a live answer must not get a snapshot.
    internal static bool ApiDidNotAnswer(ForwarderError error, Exception? exception) =>
        error == ForwarderError.RequestTimedOut
        || (error is ForwarderError.Request or ForwarderError.RequestCanceled && (CouldNotConnect(exception) || TimedOutConnecting(exception)));

    // The connection handler's own connect timeout is a TimeoutException somewhere in the failure.
    private static bool TimedOutConnecting(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is TimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    // The connection could not be made: refused, or no route to the host or network, or the name did not resolve. A reset of a
    // connection that was made is not that, whatever else a SocketException says.
    internal static bool CouldNotConnect(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is System.Net.Sockets.SocketException
                {
                    SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused
                        or System.Net.Sockets.SocketError.HostUnreachable
                        or System.Net.Sockets.SocketError.NetworkUnreachable
                        or System.Net.Sockets.SocketError.HostNotFound
                        or System.Net.Sockets.SocketError.TryAgain
                        or System.Net.Sockets.SocketError.NoData,
                }
                or HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError })
            {
                return true;
            }
        }

        return false;
    }

    // Reads the start of the body (at most JsonBodyReader.MaxBytes + 1 bytes: one more than the API allows is enough to know it is
    // too large) and puts it back in front of the rest, so the forward sends exactly what the client sent.
    private static async Task<ReadOnlyMemory<byte>> BufferBodyAsync(HttpContext context)
    {
        var original = context.Request.Body;
        var buffer = new byte[JsonBodyReader.MaxBytes + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await original.ReadAsync(buffer.AsMemory(length), context.RequestAborted);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        var prefix = buffer.AsMemory(0, length);
        context.Request.Body = new ReplayStream(prefix, original);
        return prefix;
    }

    public void Dispose() => client.Dispose();

    private static Task WriteOfflineAsync(HttpContext context)
    {
        var response = context.Response;
        response.Clear();
        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        response.Headers.RetryAfter = "30";
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = "Service unavailable",
            Detail = "The service is offline right now. Please try again later.",
        };
        problem.Extensions[ProblemTrace.Member] = ProblemTrace.Id(System.Diagnostics.Activity.Current?.Id, context.TraceIdentifier);
        return response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
    }
}

// Builds the request to the API from the client's, minus everything the client must not control.
internal sealed class EdgeTransformer(EdgeSettings settings) : HttpTransformer
{
    // Never forwarded from the client: the edge's own headers, Cloudflare's client address and country, and every
    // forwarding header (X-Forwarded-*, Forwarded). The edge adds none of the standard ones; its own X-Client-Proto (the
    // browser's scheme, told by the listener) replaces any the client sent.
    private static readonly string[] Dropped =
    [
        EdgeHeaders.Key,
        EdgeHeaders.ClientIp,
        EdgeHeaders.ClientProto,
        EdgeHeaders.CfConnectingIp,
        EdgeHeaders.CfIpCountry,
        EdgeHeaders.ClientCountry,
        EdgeHeaders.Replay,
        "Forwarded",
    ];

    // The edge's own answers carry X-Data-As-Of and a proxied one never does: an upstream value of it is dropped, so a page that reads
    // the header knows the edge wrote it.
    public override async ValueTask<bool> TransformResponseAsync(
        HttpContext httpContext,
        HttpResponseMessage? proxyResponse,
        CancellationToken cancellationToken)
    {
        var result = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
        httpContext.Response.Headers.Remove(OfflineReads.AsOfHeader);
        return result;
    }

    public override async ValueTask TransformRequestAsync(
        HttpContext httpContext,
        HttpRequestMessage proxyRequest,
        string destinationPrefix,
        CancellationToken cancellationToken)
    {
        // Copies the client's headers and builds the destination address (path and query unchanged).
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

        // The default outbound Host: the API's, not the original.
        proxyRequest.Headers.Host = null;

        foreach (var name in proxyRequest.Headers.Select(h => h.Key).ToList())
        {
            if (Dropped.Contains(name, StringComparer.OrdinalIgnoreCase)
                || name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))
            {
                proxyRequest.Headers.Remove(name);
            }
        }

        var connection = httpContext.Connection;
        var client = ClientIpSource.Resolve(
            connection.RemoteIpAddress,
            connection.LocalPort,
            settings.TunnelPort,
            httpContext.Request.Headers[EdgeHeaders.CfConnectingIp]);
        proxyRequest.Headers.TryAddWithoutValidation(EdgeHeaders.Key, settings.Key);
        proxyRequest.Headers.TryAddWithoutValidation(EdgeHeaders.ClientIp, ClientIpSource.Format(client));
        proxyRequest.Headers.TryAddWithoutValidation(
            EdgeHeaders.ClientProto,
            ClientIpSource.Proto(connection.LocalPort, settings.TunnelPort));

        // The visitor's country (tunnel listener only), from Cloudflare's header and never from a client's own.
        var country = ClientIpSource.Country(
            connection.LocalPort,
            settings.TunnelPort,
            httpContext.Request.Headers[EdgeHeaders.CfIpCountry]);
        if (country is not null)
        {
            proxyRequest.Headers.TryAddWithoutValidation(EdgeHeaders.ClientCountry, country);
        }
    }
}

// The bytes already read from a request body, followed by the rest of it, as one forward-only stream.
internal sealed class ReplayStream(ReadOnlyMemory<byte> prefix, Stream rest) : Stream
{
    private int position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (position < prefix.Length)
        {
            var count = Math.Min(buffer.Length, prefix.Length - position);
            prefix.Slice(position, count).CopyTo(buffer);
            position += count;
            return count;
        }

        return await rest.ReadAsync(buffer, cancellationToken);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
