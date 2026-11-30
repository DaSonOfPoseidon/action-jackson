using Microsoft.AspNetCore.Antiforgery;

namespace ActionJackson.Api.Admin;

// Marks an endpoint that AntiforgeryFilter guards, so a test can list every route that is not guarded.
internal sealed class AntiforgeryProtectedMetadata;

// Invariant 3: every state-changing admin request carries a valid antiforgery token. Minimal APIs validate one
// only for a form-bound endpoint, and the admin's endpoints take JSON, so this filter is the check. It sits on
// the admin group, which every admin endpoint is mapped on.
internal sealed class AntiforgeryFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    internal const string Detail = "The request's antiforgery token is missing or invalid. Reload the page and try again.";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var method = http.Request.Method;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method))
        {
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
