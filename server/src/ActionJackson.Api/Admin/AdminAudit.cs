using System.Text.Json;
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

    // What the audit rows of a user are about (core.audit_log.entity_type).
    public const string UserEntity = "user";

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
}
