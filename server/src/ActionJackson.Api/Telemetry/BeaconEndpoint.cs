using ActionJackson.Api.Admin;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Core;
using ActionJackson.Core.Telemetry;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Telemetry;

// The telemetry beacon of the public sites: POST /api/{site}/beacon takes page views, web vitals and browser errors
// and answers 204 with nothing else. It is public and unauthenticated, so it only ever writes, and answers nothing a
// caller could read.
//
// What is stored and what is not (invariant 1: everything here is client input): no IP address, no cookie and no
// client id are stored or set, a page view or vital keeps a device class and never the raw User-Agent, the country is
// the edge's (from Cloudflare, not the client), and a referrer is reduced to its host. A browser error keeps the
// User-Agent cut to 512 characters, as a server error does. The page never depends on this endpoint (invariant 6).
public static class BeaconEndpoint
{
    public static IServiceCollection AddTelemetry(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<TelemetryOptions>()
            .BindConfiguration(TelemetryOptions.Section)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TelemetryOptions>, TelemetryOptionsValidator>();
        services.TryAddSingleton<ClientErrorWriteLimit>();
        services.AddSingleton<TelemetryQueue>();
        services.AddSingleton<TelemetryWriter>();
        services.AddHostedService(provider => provider.GetRequiredService<TelemetryWriter>());
        services.AddSingleton<RetentionService>();
        services.AddHostedService(provider => provider.GetRequiredService<RetentionService>());
        return services;
    }

    // The route value is the site, checked exactly (a site that is not main, lan, car or dev, or is not in lower case,
    // is a 404). It is mapped for all four sites whatever MapPublicForms maps.
    public static IEndpointRouteBuilder MapBeacon(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/{site}/beacon", PostAsync)
            .RequireRateLimiting(RateLimitPolicies.Beacon)
            .WithMetadata(NoCookieAuthentication.Instance);
        return app;
    }

    private static async Task<IResult> PostAsync(
        string site,
        HttpContext http,
        TelemetryQueue queue,
        IServiceScopeFactory scopes,
        TimeProvider clock,
        ILoggerFactory loggers,
        ClientErrorWriteLimit writeLimit,
        CancellationToken cancellationToken)
    {
        if (!PublicSites.TryParse(site, out var parsedSite))
        {
            return Results.NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<BeaconInput>(
            http.Request,
            cancellationToken,
            BeaconLimits.MaxBodyBytes,
            allowPlainText: true);
        if (failure is not null)
        {
            return failure;
        }

        var (errors, events) = BeaconValidator.Validate(input, parsedSite);
        if (!errors.IsValid)
        {
            return PublicForms.Invalid(errors);
        }

        var userAgent = http.Request.Headers.UserAgent.ToString();
        var device = DeviceClass.Of(userAgent);
        if (device == DeviceClass.Bot)
        {
            // A crawler or a headless browser: its traffic is not a visitor's, so nothing is written.
            return NoContent(http);
        }

        var now = clock.GetUtcNow();
        var country = http.GetClientCountry();
        foreach (var view in events.Views)
        {
            queue.Enqueue(new TelemetryRow(
                new PageView
                {
                    Site = parsedSite,
                    Path = view.Path,
                    ReferrerHost = view.ReferrerHost,
                    Country = country,
                    DeviceClass = device,
                    At = now,
                },
                null));
        }

        foreach (var vital in events.Vitals)
        {
            queue.Enqueue(new TelemetryRow(
                null,
                new WebVital { Site = parsedSite, Path = vital.Path, Metric = vital.Metric, Value = vital.Value, At = now }));
        }

        if (events.Errors.Count > 0)
        {
            var cut = userAgent.Length > BeaconLimits.MaxUserAgent ? userAgent[..BeaconLimits.MaxUserAgent] : userAgent;
            var rows = events.Errors.Select(error => new ClientError
            {
                Source = ErrorSource.Browser,
                Site = parsedSite,
                Fingerprint = BrowserErrorFingerprint.Of(parsedSite, error.Name, error.Message, error.Stack),
                Type = error.Name,
                Message = error.Message,
                Stack = error.Stack,
                Url = error.Path,
                UserAgent = cut.Length > 0 ? cut : null,
                FirstSeen = now,
                LastSeen = now,
            }).ToList();
            await RecordErrorsAsync(scopes, rows, loggers.CreateLogger("ActionJackson.Api.Telemetry.Beacon"), writeLimit.Value);
        }

        return NoContent(http);
    }

    // Errors are upserts and rare, so they are written now, under the short limit of the server error recorder (the
    // ClientErrorWriteLimit, 2 seconds unless a test host sets another): its own scope and time, not the request's,
    // because the page that sent the beacon may already be gone. A failure is logged and never fails the answer.
    private static async Task RecordErrorsAsync(IServiceScopeFactory scopes, List<ClientError> rows, ILogger logger, TimeSpan limit)
    {
        var write = WriteAsync(scopes, rows, limit);
        try
        {
            // WaitAsync enforces the limit even when the driver ignores the token.
            await write.WaitAsync(limit, CancellationToken.None);
        }
        catch (Exception e)
        {
            // The abandoned write may still fail later: observe that, so it is never unhandled.
            _ = write.ContinueWith(
                finished => finished.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            logger.LogWarning(e, "Could not record {Count} browser errors.", rows.Count);
        }
    }

    private static async Task WriteAsync(IServiceScopeFactory scopes, List<ClientError> rows, TimeSpan limit)
    {
        using var timeout = new CancellationTokenSource(limit);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        foreach (var row in rows)
        {
            await ClientErrorStore.UpsertAsync(db, row, timeout.Token);
        }
    }

    // 204, never cached, and no body, cookie or other header a caller could use.
    private static IResult NoContent(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        return Results.NoContent();
    }
}

// How long the beacon waits for the write of a browser error: the server error recorder's limit, 2 seconds. It is a
// value from DI, as the recorder's own Limit is, so a test host can give it a long one and still read the row on a
// busy machine.
public sealed class ClientErrorWriteLimit
{
    public TimeSpan Value { get; init; } = ServerErrorRecorder.RecordTimeout;
}

internal sealed class TelemetryOptionsValidator : IValidateOptions<TelemetryOptions>
{
    public ValidateOptionsResult Validate(string? name, TelemetryOptions options) =>
        options.Problem() is { } problem ? ValidateOptionsResult.Fail(problem) : ValidateOptionsResult.Success;
}
