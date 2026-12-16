using ActionJackson.Core.Http;
using ActionJackson.Edge.Offline;
using ActionJackson.Edge.Platform;
using ActionJackson.Edge.Proxy;
using ActionJackson.Edge.Routing;
using ActionJackson.Edge.Sites;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ActionJackson.Edge;

// The edge's wiring in two calls, so a test can build a host with exactly the production pipeline.
internal static class EdgeExtensions
{
    // Services and settings. Throws when the settings or contracts/sites.json are unusable, so the edge never starts
    // half configured (and the message never contains the key).
    public static WebApplicationBuilder AddEdge(this WebApplicationBuilder builder)
    {
        var settings = EdgeSettings.Load(builder.Configuration);
        var registry = SiteRegistry.LoadEmbedded();

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(registry);
        builder.Services.AddSingleton<HostResolver>();
        builder.Services.AddSingleton(new RedirectRules(registry, settings.PublicScheme));
        builder.Services.AddSingleton<SiteFiles>();
        builder.Services.AddHttpForwarder();

        // The offline answers write problem documents through Results.Problem, like the API's: they carry its traceId too.
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context =>
                context.ProblemDetails.Extensions[ProblemTrace.Member] =
                    ProblemTrace.Id(System.Diagnostics.Activity.Current?.Id, context.HttpContext.TraceIdentifier));

        // The snapshot of the public reads and what keeps it fresh (Offline/). The clock is replaceable by a test.
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<EdgeDatabase>();
        builder.Services.AddSingleton<SnapshotStore>();
        builder.Services.AddSingleton<QueueStore>();
        builder.Services.AddSingleton<SnapshotRefresher>();
        builder.Services.AddSingleton<ApiHealth>();
        builder.Services.AddSingleton<OfflineReplayer>();
        builder.Services.AddHostedService<OfflineWorker>();
        builder.Services.AddSingleton(_ => new OfflineRateLimits(
            RatePolicies.CatalogRead,
            RatePolicies.QuoteCalculate,
            RatePolicies.ConsultationCreate,
            RatePolicies.Booking));
        builder.Services.AddSingleton<OfflineReads>();
        builder.Services.AddSingleton<OfflineIntake>();
        builder.Services.AddSingleton<ApiProxy>();
        return builder;
    }

    // The middleware, in this order: security headers, error handler, /healthz, redirects, the upload body limit, then the /api proxy
    // endpoint, and the site files for everything else.
    public static WebApplication UseEdge(this WebApplication app)
    {
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseExceptionHandler(errors => errors.Run(WriteServerErrorAsync));
        app.UseMiddleware<HealthMiddleware>();
        app.UseMiddleware<RedirectMiddleware>();
        app.UseMiddleware<UploadLimitMiddleware>();

        // /api and /api/*, on every host, with any method. Matched by routing before the files middleware runs.
        app.Map("/api", (HttpContext context, ApiProxy proxy) => proxy.HandleAsync(context));
        app.Map("/api/{**rest}", (HttpContext context, ApiProxy proxy) => proxy.HandleAsync(context));
        app.UseMiddleware<SiteFilesMiddleware>();
        return app;
    }

    // An unexpected failure: a fixed sentence, never the exception, its message or the path of a file.
    private static Task WriteServerErrorAsync(HttpContext context)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "Server error",
            Detail = "An unexpected error occurred.",
        };
        problem.Extensions[ProblemTrace.Member] = ProblemTrace.Id(System.Diagnostics.Activity.Current?.Id, context.TraceIdentifier);
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        return context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
    }
}
