using ActionJackson.Api.Attachments;
using ActionJackson.Api.Platform;

namespace ActionJackson.Api.Admin;

// The admin API, under /api/admin. Every admin endpoint is mapped on the group MapAdmin returns, and that
// group is where the rules live: the Admin policy, the admin rate limit and the antiforgery check. An endpoint
// mapped anywhere else under /api/admin fails the route invariant test.
public static class AdminEndpoints
{
    public static RouteGroupBuilder MapAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin")
            .RequireAuthorization(AdminPolicies.Admin)
            .RequireRateLimiting(RateLimitPolicies.Admin)
            .AddAntiforgeryProtection();

        var auth = admin.MapGroup("/auth");

        // 204 with the antiforgery cookie and a readable XSRF-TOKEN. Anonymous, since the login needs the token.
        auth.MapGet("/antiforgery", (AdminSignIn signIn, HttpContext http) => signIn.Antiforgery(http))
            .AllowAnonymous();

        // 204 and the auth cookie, or the same 401 for every kind of failure.
        auth.MapPost("/login", (AdminSignIn signIn, HttpContext http, CancellationToken cancellationToken) =>
                signIn.LoginAsync(http, cancellationToken))
            .AllowAnonymous();

        auth.MapPost("/logout", (AdminSignIn signIn, HttpContext http, CancellationToken cancellationToken) =>
            signIn.LogoutAsync(http, cancellationToken));

        auth.MapGet("/me", (AdminSignIn signIn, HttpContext http) => signIn.Me(http));

        // Consultation requests of both business sites. The list reads each site through its own context; the
        // detail and the update name one site in the route, and the handler checks it is lan or car.
        admin.MapGet("/consultations", (ConsultationAdmin consultations, HttpContext http, CancellationToken cancellationToken) =>
            consultations.ListAsync(http, cancellationToken));

        admin.MapGet(
            "/{site}/consultations/{requestNumber}",
            (ConsultationAdmin consultations, string site, string requestNumber, HttpContext http, CancellationToken cancellationToken) =>
                consultations.GetAsync(site, requestNumber, http, cancellationToken));

        admin.MapPatch(
            "/{site}/consultations/{requestNumber}",
            (ConsultationAdmin consultations, string site, string requestNumber, HttpContext http, CancellationToken cancellationToken) =>
                consultations.PatchAsync(site, requestNumber, http, cancellationToken));

        // The public writes the edge queued while the API was down and the API then refused, of both business sites. The list reads each
        // site through its own context; the detail and the resolve name one site in the route (lan or car, checked in the handler) and an id.
        admin.MapGet("/offline-refusals", (OfflineRefusalAdmin refusals, HttpContext http, CancellationToken cancellationToken) =>
            refusals.ListAsync(http, cancellationToken));

        admin.MapGet(
            "/{site}/offline-refusals/{id}",
            (OfflineRefusalAdmin refusals, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                refusals.GetAsync(site, id, http, cancellationToken));

        admin.MapDelete(
            "/{site}/offline-refusals/{id}",
            (OfflineRefusalAdmin refusals, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                refusals.ResolveAsync(site, id, http, cancellationToken));

        // Quotes of both business sites. The list reads each site through its own context; everything else names one
        // site in the route, and the handler checks it is lan or car. The number is 8 digits, checked in the handler.
        // `builder` is a literal segment, so it is never taken for a quote number.
        admin.MapGet("/quotes", (QuoteAdmin quotes, HttpContext http, CancellationToken cancellationToken) =>
            quotes.ListAsync(http, cancellationToken));

        admin.MapGet(
            "/{site}/quotes/builder",
            (QuoteAdmin quotes, string site, HttpContext http, CancellationToken cancellationToken) =>
                quotes.BuilderAsync(site, http, cancellationToken));

        admin.MapGet(
            "/{site}/quotes/{quoteNumber}",
            (QuoteAdmin quotes, string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken) =>
                quotes.GetAsync(site, quoteNumber, http, cancellationToken));

        admin.MapPatch(
            "/{site}/quotes/{quoteNumber}",
            (QuoteAdmin quotes, string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken) =>
                quotes.PatchAsync(site, quoteNumber, http, cancellationToken));

        admin.MapPost(
            "/{site}/quotes/{quoteNumber}/calculate",
            (QuoteAdmin quotes, string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken) =>
                quotes.CalculateAsync(site, quoteNumber, http, cancellationToken));

        admin.MapPut(
            "/{site}/quotes/{quoteNumber}/lines",
            (QuoteAdmin quotes, string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken) =>
                quotes.PutLinesAsync(site, quoteNumber, http, cancellationToken));

        // A quote's invoice, and the invoices of both business sites with their payments. The conversion names the
        // quote's site and number (8 digits) in the route; everything else names one site and an invoice number
        // (INV-YYYY-NNNN), both checked in the handler. The list reads each site through its own context.
        admin.MapPost(
            "/{site}/quotes/{quoteNumber}/invoice",
            (InvoiceAdmin invoices, string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken) =>
                invoices.ConvertAsync(site, quoteNumber, http, cancellationToken));

        admin.MapGet("/invoices", (InvoiceAdmin invoices, HttpContext http, CancellationToken cancellationToken) =>
            invoices.ListAsync(http, cancellationToken));

        admin.MapGet(
            "/{site}/invoices/{invoiceNumber}",
            (InvoiceAdmin invoices, string site, string invoiceNumber, HttpContext http, CancellationToken cancellationToken) =>
                invoices.GetAsync(site, invoiceNumber, http, cancellationToken));

        admin.MapPatch(
            "/{site}/invoices/{invoiceNumber}",
            (InvoiceAdmin invoices, string site, string invoiceNumber, HttpContext http, CancellationToken cancellationToken) =>
                invoices.PatchAsync(site, invoiceNumber, http, cancellationToken));

        admin.MapPost(
            "/{site}/invoices/{invoiceNumber}/payments",
            (InvoiceAdmin invoices, string site, string invoiceNumber, HttpContext http, CancellationToken cancellationToken) =>
                invoices.AddPaymentAsync(site, invoiceNumber, http, cancellationToken));

        admin.MapDelete(
            "/{site}/invoices/{invoiceNumber}/payments/{paymentId}",
            (InvoiceAdmin invoices, string site, string invoiceNumber, string paymentId, HttpContext http, CancellationToken cancellationToken) =>
                invoices.RemovePaymentAsync(site, invoiceNumber, paymentId, http, cancellationToken));

        // Appointments of both business sites, and each site's opening hours. The list reads each site through its
        // own context; everything else names one site in the route, and the handler checks it is lan or car. The
        // id is a GUID and the date a YYYY-MM-DD, both checked in the handler.
        admin.MapGet("/appointments", (AppointmentAdmin appointments, HttpContext http, CancellationToken cancellationToken) =>
            appointments.ListAsync(http, cancellationToken));

        admin.MapGet(
            "/{site}/appointments/{id}",
            (AppointmentAdmin appointments, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                appointments.GetAsync(site, id, http, cancellationToken));

        admin.MapGet(
            "/{site}/appointments/{id}/availability",
            (AppointmentAdmin appointments, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                appointments.StartsAsync(site, id, http, cancellationToken));

        admin.MapPatch(
            "/{site}/appointments/{id}",
            (AppointmentAdmin appointments, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                appointments.PatchAsync(site, id, http, cancellationToken));

        admin.MapGet(
            "/{site}/availability",
            (AvailabilityAdmin availability, string site, HttpContext http, CancellationToken cancellationToken) =>
                availability.GetAsync(site, http, cancellationToken));

        admin.MapPut(
            "/{site}/availability/rules",
            (AvailabilityAdmin availability, string site, HttpContext http, CancellationToken cancellationToken) =>
                availability.PutRulesAsync(site, http, cancellationToken));

        admin.MapPost(
            "/{site}/availability/blackouts",
            (AvailabilityAdmin availability, string site, HttpContext http, CancellationToken cancellationToken) =>
                availability.AddBlackoutAsync(site, http, cancellationToken));

        admin.MapDelete(
            "/{site}/availability/blackouts/{date}",
            (AvailabilityAdmin availability, string site, string date, HttpContext http, CancellationToken cancellationToken) =>
                availability.RemoveBlackoutAsync(site, date, http, cancellationToken));

        // Each site's settings (the labor rate) and catalog. Everything names one site in the route, and the handler checks it is
        // lan or car; the id is a GUID, checked in the handler. Deleting an item is for a superadmin only, on top of the group's
        // policy (AdminRouteInvariantTests lists it).
        admin.MapGet(
            "/{site}/settings",
            (SettingsAdmin settings, string site, HttpContext http, CancellationToken cancellationToken) =>
                settings.GetAsync(site, http, cancellationToken));

        admin.MapPut(
            "/{site}/settings",
            (SettingsAdmin settings, string site, HttpContext http, CancellationToken cancellationToken) =>
                settings.PutAsync(site, http, cancellationToken));

        admin.MapGet(
            "/{site}/catalog",
            (CatalogAdmin catalog, string site, HttpContext http, CancellationToken cancellationToken) =>
                catalog.ListAsync(site, http, cancellationToken));

        admin.MapPost(
            "/{site}/catalog",
            (CatalogAdmin catalog, string site, HttpContext http, CancellationToken cancellationToken) =>
                catalog.CreateAsync(site, http, cancellationToken));

        admin.MapGet(
            "/{site}/catalog/{id}",
            (CatalogAdmin catalog, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                catalog.GetAsync(site, id, http, cancellationToken));

        admin.MapPut(
            "/{site}/catalog/{id}",
            (CatalogAdmin catalog, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                catalog.PutAsync(site, id, http, cancellationToken));

        admin.MapPatch(
            "/{site}/catalog/{id}/active",
            (CatalogAdmin catalog, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                catalog.PatchActiveAsync(site, id, http, cancellationToken));

        admin.MapPut(
            "/{site}/catalog/{id}/components",
            (CatalogAdmin catalog, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                catalog.PutComponentsAsync(site, id, http, cancellationToken));

        admin.MapDelete(
            "/{site}/catalog/{id}",
            (CatalogAdmin catalog, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                catalog.DeleteAsync(site, id, http, cancellationToken))
            .RequireAuthorization(AdminPolicies.SuperAdmin);

        // The car site's vehicle price list: the make, model, years and service that price a car quote at once. The handler checks that
        // the site is exactly car (lan has the table, unused, and no route) and the id is a GUID. Any admin may change it.
        admin.MapGet(
            "/{site}/vehicle-prices",
            (VehiclePriceAdmin prices, string site, HttpContext http, CancellationToken cancellationToken) =>
                prices.ListAsync(site, http, cancellationToken));

        admin.MapPost(
            "/{site}/vehicle-prices",
            (VehiclePriceAdmin prices, string site, HttpContext http, CancellationToken cancellationToken) =>
                prices.CreateAsync(site, http, cancellationToken));

        admin.MapGet(
            "/{site}/vehicle-prices/{id}",
            (VehiclePriceAdmin prices, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                prices.GetAsync(site, id, http, cancellationToken));

        admin.MapPut(
            "/{site}/vehicle-prices/{id}",
            (VehiclePriceAdmin prices, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                prices.PutAsync(site, id, http, cancellationToken));

        admin.MapPatch(
            "/{site}/vehicle-prices/{id}/active",
            (VehiclePriceAdmin prices, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                prices.PatchActiveAsync(site, id, http, cancellationToken));

        admin.MapDelete(
            "/{site}/vehicle-prices/{id}",
            (VehiclePriceAdmin prices, string site, string id, HttpContext http, CancellationToken cancellationToken) =>
                prices.DeleteAsync(site, id, http, cancellationToken));

        // The telemetry the public sites and the API reported: views per day with the top pages, referrers, countries and devices,
        // and the errors, grouped. Read-only. `telemetry` is a literal segment, so it is never taken for a site. The window, the
        // cursor, the source and the id are checked in the handler.
        admin.MapGet("/telemetry/visits", (TelemetryAdmin telemetry, HttpContext http, CancellationToken cancellationToken) =>
            telemetry.VisitsAsync(http, cancellationToken));

        admin.MapGet("/telemetry/errors", (TelemetryAdmin telemetry, HttpContext http, CancellationToken cancellationToken) =>
            telemetry.ErrorsAsync(http, cancellationToken));

        admin.MapGet(
            "/telemetry/errors/{source}/{id}",
            (TelemetryAdmin telemetry, string source, string id, HttpContext http, CancellationToken cancellationToken) =>
                telemetry.ErrorAsync(source, id, http, cancellationToken));

        // The performance: web vitals p75 per page and metric, and the API's latency p50 and p95 per route. Read-only. The window is
        // the visits' and is checked in the handler.
        admin.MapGet("/telemetry/performance", (PerformanceAdmin performance, HttpContext http, CancellationToken cancellationToken) =>
            performance.PerformanceAsync(http, cancellationToken));

        // How the host is: the database, the email outbox's depth and whether SMTP is set. Read-only. `status` is a literal
        // segment, so it is never taken for a site.
        admin.MapGet("/status", (HostStatusAdmin status, HttpContext http, CancellationToken cancellationToken) =>
            status.StatusAsync(http, cancellationToken));

        // Files on a quote, an invoice or an appointment. One route set per kind of owner, each on its own record's route shape.
        // The upload and download rate limits sit on top of the group's admin limit (a filter: the middleware applies one
        // policy per endpoint). The type is decided by the file's bytes in Core; the cap and the framing are Core's too.
        foreach (var (kind, segment) in AttachmentAdmin.Owners)
        {
            var root = $"/{{site}}/{segment}/{{owner}}/attachments";

            admin.MapGet(
                root,
                (AttachmentAdmin attachments, string site, string owner, HttpContext http, CancellationToken cancellationToken) =>
                    attachments.ListAsync(kind, site, owner, http, cancellationToken));

            admin.MapPost(
                root,
                (AttachmentAdmin attachments, string site, string owner, HttpContext http, CancellationToken cancellationToken) =>
                    attachments.UploadAsync(kind, site, owner, http, cancellationToken))
                .AddEndpointFilter(new PolicyLimitFilter(RateLimitPolicies.Upload));

            admin.MapGet(
                $"{root}/{{attachmentId}}",
                (AttachmentAdmin attachments, string site, string owner, string attachmentId, HttpContext http, CancellationToken cancellationToken) =>
                    attachments.DownloadAsync(kind, site, owner, attachmentId, http, cancellationToken))
                .AddEndpointFilter(new PolicyLimitFilter(RateLimitPolicies.Download));

            admin.MapDelete(
                $"{root}/{{attachmentId}}",
                (AttachmentAdmin attachments, string site, string owner, string attachmentId, HttpContext http, CancellationToken cancellationToken) =>
                    attachments.DeleteAsync(kind, site, owner, attachmentId, http, cancellationToken));
        }

        return admin;
    }
}
