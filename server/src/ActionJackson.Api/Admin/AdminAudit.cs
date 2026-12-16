using System.Text.Json;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;

namespace ActionJackson.Api.Admin;

// The names of the audit events of the admin's accounts (core.audit_log.action), in one place.
public static class AuditActions
{
    public const string Login = "login";
    public const string LoginFailed = "login-failed";
    public const string Lockout = "lockout";
    public const string Logout = "logout";
    public const string CreateAdmin = "create-admin";
    public const string ConsultationUpdate = "consultation-update";
    public const string AppointmentUpdate = "appointment-update";
    public const string QuoteUpdate = "quote-update";
    public const string QuotePrice = "quote-price";
    public const string InvoiceCreate = "invoice-create";
    public const string InvoiceUpdate = "invoice-update";
    public const string PaymentAdd = "payment-add";
    public const string PaymentRemove = "payment-remove";
    public const string AvailabilityRulesUpdate = "availability-rules-update";
    public const string BlackoutAdd = "blackout-add";
    public const string BlackoutRemove = "blackout-remove";
    public const string SettingsUpdate = "settings-update";
    public const string CatalogCreate = "catalog-create";
    public const string CatalogUpdate = "catalog-update";
    public const string CatalogActive = "catalog-active";
    public const string CatalogComponents = "catalog-components";
    public const string CatalogDelete = "catalog-delete";
    public const string VehiclePriceCreate = "vehicle-price-create";
    public const string VehiclePriceUpdate = "vehicle-price-update";
    public const string VehiclePriceActive = "vehicle-price-active";
    public const string VehiclePriceDelete = "vehicle-price-delete";
    public const string OfflineRefusalResolve = "offline-refusal-resolve";

    // What the audit rows of a user are about (core.audit_log.entity_type).
    public const string UserEntity = "user";
    public const string ConsultationEntity = "consultation";
    public const string AppointmentEntity = "appointment";
    public const string QuoteEntity = "quote";
    public const string InvoiceEntity = "invoice";
    public const string AvailabilityEntity = "availability";
    public const string SettingsEntity = "settings";
    public const string CatalogEntity = "catalog-item";
    public const string VehiclePriceEntity = "vehicle-price";
    public const string OfflineRefusalEntity = "offline-refusal";

    // The entity id of the audit row of a site's labor rate (the one setting the admin edits).
    public const string LaborRateId = "labor-rate";

    // The entity id of the audit row of a site's whole opening-rule set (a blackout's is its date).
    public const string RulesId = "rules";

    // Who a row is about when nobody is signed in and the email is not known.
    public const string Anonymous = "anonymous";

    // The address of a row written by the command line, which has no client.
    public const string CommandLine = "cli";
}

// Why a sign-in failed, as the audit row says it. The client is never told: its answer is the same for all of them.
public static class LoginFailure
{
    public const string UnknownUser = "unknown-user";
    public const string BadPassword = "bad-password";
    public const string Locked = "locked";
    public const string NotAllowed = "not-allowed";
    public const string NoRole = "no-role";
}

// Writes a core.audit_log row for an event of the admin's accounts. The data is a small JSON object and never
// holds a password, a token or a cookie: callers pass a reason or a role, and nothing the client sent.
public sealed class AdminAudit(CoreDbContext core, TimeProvider clock)
{
    public async Task WriteAsync(
        string action,
        string actor,
        string entityId,
        string ip,
        object? data = null,
        CancellationToken cancellationToken = default)
    {
        core.AuditLog.Add(new AuditLogEntry
        {
            At = clock.GetUtcNow(),
            Actor = actor,
            Site = null,
            Action = action,
            EntityType = AuditActions.UserEntity,
            EntityId = entityId,
            Data = data is null ? "{}" : JsonSerializer.Serialize(data),
            Ip = ip,
        });
        await core.SaveChangesAsync(cancellationToken);
    }

    // A row about a record of one business site (a consultation request, later a quote or an invoice): the site,
    // the kind of record and its number say which. The data is small and never holds what the admin typed into a
    // note, only what changed ("notesChanged": true), and the caller says it. Saves core, so inside a
    // BusinessTransaction it joins the transaction and the row exists only if the business change does.
    public async Task WriteForSiteAsync(
        Site site,
        string action,
        string entityType,
        string entityId,
        string actor,
        string ip,
        object? data = null,
        CancellationToken cancellationToken = default)
    {
        core.AuditLog.Add(new AuditLogEntry
        {
            At = clock.GetUtcNow(),
            Actor = actor,
            Site = site,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Data = data is null ? "{}" : JsonSerializer.Serialize(data),
            Ip = ip,
        });
        await core.SaveChangesAsync(cancellationToken);
    }
}
