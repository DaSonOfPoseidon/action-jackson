using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace ActionJackson.Api.Admin;

// Marks an endpoint that AntiforgeryFilter guards, so a test can list every route that is not guarded.
internal sealed class AntiforgeryProtectedMetadata;

// Invariant 3: every state-changing admin request carries a valid antiforgery token. Minimal APIs validate one
// only for a form-bound endpoint, and the admin's endpoints take JSON, so this filter is the check. It sits on
// the admin group, which every admin endpoint is mapped on.
internal sealed class AntiforgeryFilter(IAntiforgery antiforgery, IOptions<AntiforgeryOptions> options) : IEndpointFilter
{
    internal const string Detail = "The request's antiforgery token is missing or invalid. Reload the page and try again.";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var method = http.Request.Method;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method))
        {
            // The header is the only place the token is read from. Asked for without it, the framework would look for the token in
            // the form, which means reading (buffering) the whole body of a multipart upload before the endpoint's limits apply.
            if (!http.Request.Headers.TryGetValue(options.Value.HeaderName!, out var header) || StringValues.IsNullOrEmpty(header))
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: Detail);
            }

            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: Detail);
            }
        }

        return await next(context);
    }
}

public static class AntiforgeryEndpointExtensions
{
    // Guards every endpoint of the group, whatever its method.
    public static TBuilder AddAntiforgeryProtection<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter<TBuilder, AntiforgeryFilter>().WithMetadata(new AntiforgeryProtectedMetadata());
}
