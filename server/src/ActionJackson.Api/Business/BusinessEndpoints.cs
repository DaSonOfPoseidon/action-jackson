using ActionJackson.Api.Platform;
using ActionJackson.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ActionJackson.Api.Business;

// The public endpoints of a business site, under /api/{site}: the forms, the availability list and the
// booking. The site is captured here, by the group, and every handler gets it from this closure: a request
// can never name another one.
public static class BusinessEndpoints
{
    public static IServiceCollection AddPublicForms(this IServiceCollection services)
    {
        // Tests replace both to control time and numbers.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDocumentNumbers, RandomDocumentNumbers>();
        services.AddScoped<OfflineReplays>();
        services.AddScoped<PublicForms>();
        services.AddScoped<AppointmentBooking>();
        return services;
    }

    // Maps a business site's public routes. Lan has the whole set; car has the forms, the booking and the quote's price check
    // (POST /quotes/calculate), and no published price list: its quote is a request that the admin prices, unless the vehicle is
    // on the vehicle price list, and that list is never published (GET /quotes/pricing is not mapped for car). Throws at startup for any other site, or when the
    // site's option file is wrong.
    public static IEndpointRouteBuilder MapPublicForms(this IEndpointRouteBuilder app, Site site)
    {
        switch (site)
        {
            case Site.Lan:
                _ = SiteOptions.For(site);
                break;
            case Site.Car:
                _ = CarOptions.Instance;
                break;
            default:
                throw new InvalidOperationException($"The {site.Schema()} site has no public forms.");
        }

        var group = app.MapGroup($"/api/{site.Schema()}");

        if (site == Site.Lan)
        {
            group.MapGet(
                    "/quotes/pricing",
                    (PublicForms forms, CancellationToken cancellationToken) => forms.PricingAsync(site, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.CatalogRead);

            group.MapPost(
                    "/quotes/calculate",
                    (PublicForms forms, HttpRequest request, CancellationToken cancellationToken) =>
                        forms.CalculateAsync(site, request, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.QuoteCalculate);

            group.MapPost(
                    "/quotes",
                    (PublicForms forms, HttpContext http, CancellationToken cancellationToken) =>
                        forms.CreateQuoteAsync(site, http, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.QuoteCreate);

            group.MapPost(
                    "/consultations",
                    (PublicForms forms, HttpContext http, CancellationToken cancellationToken) =>
                        forms.CreateConsultationAsync(site, http, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.ConsultationCreate);
        }
        else
        {
            group.MapPost(
                    "/quotes/calculate",
                    (PublicForms forms, HttpRequest request, CancellationToken cancellationToken) =>
                        forms.CalculateCarAsync(request, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.QuoteCalculate);

            group.MapPost(
                    "/quotes",
                    (PublicForms forms, HttpContext http, CancellationToken cancellationToken) =>
                        forms.CreateCarQuoteAsync(http, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.QuoteCreate);

            group.MapPost(
                    "/consultations",
                    (PublicForms forms, HttpContext http, CancellationToken cancellationToken) =>
                        forms.CreateCarConsultationAsync(http, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.ConsultationCreate);

            // A car install's length comes from its quote: the page asks it here, then asks for open times of that length. Car only.
            group.MapPost(
                    "/appointments/length",
                    (AppointmentBooking booking, HttpContext http, CancellationToken cancellationToken) =>
                        booking.LengthAsync(http, cancellationToken))
                .RequireRateLimiting(RateLimitPolicies.CatalogRead);
        }

        group.MapGet(
                "/availability",
                (AppointmentBooking booking, HttpRequest request, CancellationToken cancellationToken) =>
                    booking.AvailabilityAsync(site, request, cancellationToken))
            .RequireRateLimiting(RateLimitPolicies.CatalogRead);

        group.MapPost(
                "/appointments",
                (AppointmentBooking booking, HttpContext http, CancellationToken cancellationToken) =>
                    booking.CreateAsync(site, http, cancellationToken))
            .RequireRateLimiting(RateLimitPolicies.Booking);

        return app;
    }
}
