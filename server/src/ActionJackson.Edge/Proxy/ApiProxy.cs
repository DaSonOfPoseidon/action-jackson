using System.Net;
using ActionJackson.Core.Http;
using ActionJackson.Core.Offline;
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
//
// Four public writes (a consultation request or a booking, lan or car) are taken in by OfflineIntake while the API is down, and sent again
// when it is back: when the breaker says Down, or when the forward failed before the request was sent (the connection could not be made,
// or its connect timed out). Never after an activity timeout, a reset or an answer that was cut: the API may have done the work, so the
// request stays the 503 (and its retry carries the same key).
internal sealed class ApiProxy : IDisposable
{
    private readonly IHttpForwarder forwarder;
    private readonly EdgeSettings settings;
    private readonly SnapshotStore store;
    private readonly ApiHealth health;
    private readonly SnapshotRefresher refresher;
    private readonly OfflineReads offline;
    private readonly OfflineIntake intake;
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
        OfflineIntake intake,
        ILogger<ApiProxy> logger)
    {
        this.forwarder = forwarder;
        this.settings = settings;
        this.store = store;
        this.health = health;
        this.refresher = refresher;
        this.offline = offline;
        this.intake = intake;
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
        var write = OfflineIntake.Match(context.Request);
        ReadOnlyMemory<byte> body = default;
        if ((read is { } needsBody && offline.NeedsBody(needsBody)) || write is not null)
        {
            // A price check or a public write carries a small JSON body. It is read first (at most 32 KB and one byte) so that it can still
            // be forwarded, whole, and still be answered from the snapshot or taken in when the forward fails.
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

        // The breaker says Down: the write is taken in without a forward. When it cannot be (no database, a full queue, a car install, a
        // booking with no snapshot) it is forwarded as it always was, which is the 503 when the API is really down.
        var intakeAsked = false;
        if (write is { } queued && health.IsDown)
        {
            intakeAsked = true;
            if (await intake.AnswerAsync(context, queued, body))
            {
                return;
            }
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
            // The request never reached the API (its connection could not be made): taken in, once (an attempt that was refused above is
            // not asked again, since the rate limit counts each ask).
            if (write is { } failed
                && !intakeAsked
                && RequestNotSent(error, feature?.Exception)
                && await intake.AnswerAsync(context, failed, body))
            {
                return;
            }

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

    // The forward failed before the API was sent the request: the connection could not be made (refused, no route, the name did not
    // resolve), or the handler's connect timed out. These are the only failures after which the API cannot have done the work, so they
    // are the only ones a write is taken in after. YARP reports a connect timeout and an activity timeout alike as RequestTimedOut (the
    // API got the request and is slow, which is the second), so the error alone says nothing: the exception does. A request that was
    // canceled, reset, cut off or answered badly is never one, whatever its exception holds.
    internal static bool RequestNotSent(ForwarderError error, Exception? exception) =>
        error is ForwarderError.Request or ForwarderError.RequestTimedOut && (CouldNotConnect(exception) || ConnectTimedOut(exception));

    // The handler's own connect timeout: a TimeoutException that says so ("A connection could not be established within the configured
    // ConnectTimeout"), with nothing in the failure from a connection that was made (an IOException or a SocketException is a read or a
    // write on a transport, so the request may have been sent). An activity timeout has no such exception and a read that timed out has
    // an IOException; a TimeoutException of any other text is not taken for a connect timeout. If the runtime ever words it differently
    // the write is the 503 and the probe turns the breaker Down within Edge:HealthInterval, which is the safe way to be wrong.
    internal static bool ConnectTimedOut(Exception? exception)
    {
        var timedOut = false;
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is IOException or System.Net.Sockets.SocketException)
            {
                return false;
            }

            timedOut |= exception is TimeoutException && exception.Message.Contains("ConnectTimeout", StringComparison.OrdinalIgnoreCase);
        }

        return timedOut;
    }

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

    // The edge's own answers carry X-Data-As-Of and X-Queued and a proxied one never does: an upstream value of either is dropped, so a page
    // that reads the header knows the edge wrote it. X-Refusal-Kept is for the edge's own replay (the API's answer to a trusted replay):
    // it is never sent on to a visitor.
    public override async ValueTask<bool> TransformResponseAsync(
        HttpContext httpContext,
        HttpResponseMessage? proxyResponse,
        CancellationToken cancellationToken)
    {
        var result = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
        httpContext.Response.Headers.Remove(OfflineReads.AsOfHeader);
        httpContext.Response.Headers.Remove(OfflineIntake.QueuedHeader);
        httpContext.Response.Headers.Remove(RefusalKept.Header);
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
