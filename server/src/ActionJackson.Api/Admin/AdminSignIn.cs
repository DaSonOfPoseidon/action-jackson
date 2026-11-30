using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace ActionJackson.Api.Admin;

// Sign-in, sign-out and the session's token. Nothing here says whether an email has an account: every way to
// fail to sign in is the same 401, and a wrong password costs the same time whether the account exists or not.
internal sealed class AdminSignIn(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    IAntiforgery antiforgery,
    LoginThrottle throttle,
    AccountGate accounts,
    AdminAudit audit)
{
    internal const int MaxEmailLength = 256;
    internal const string WrongCredentials = "Email or password is incorrect.";
    internal const string TooManyFailures = "Too many failed sign-in attempts from this IP, please try again in 15 minutes.";

    // A password hash to check a password against when there is no account, or the account is locked, so those
    // answers take as long as a wrong password for a real one. Made once, with the default hasher.
    private static readonly Lazy<(AppUser User, string Hash)> Decoy = new(() =>
    {
        var user = new AppUser();
        return (user, new PasswordHasher<AppUser>().HashPassword(user, "a password nobody has"));
    });

    internal sealed record LoginRequest(string? Email, string? Password);

    // The antiforgery cookie, and the token as a cookie the page's script can read (and send back in a header).
    public IResult Antiforgery(HttpContext http)
    {
        IssueToken(http);
        return Results.NoContent();
    }

    public async Task<IResult> LoginAsync(HttpContext http, CancellationToken cancellationToken)
    {
        // Before anything is read or checked: an address over the limit costs the server nothing more.
        var attempt = throttle.TryBegin(ClientIp.PartitionKey(http.GetClientIp()), out var retryAfter);
        if (attempt is null)
        {
            return new TooManyFailuresResult(retryAfter);
        }

        using (attempt)
        {
            return await TryLoginAsync(http, attempt, cancellationToken);
        }
    }

    private async Task<IResult> TryLoginAsync(HttpContext http, LoginThrottle.Attempt attempt, CancellationToken cancellationToken)
    {
        var (input, failure) = await JsonBody.ReadAsync<LoginRequest>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = Validate(input!);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var email = input!.Email!.Trim();
        var password = input.Password!;

        // One check at a time per account, so the lockout counts every wrong guess.
        using var turn = await accounts.EnterAsync(email, cancellationToken);

        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            Burn(password);
            return await FailedAsync(http, attempt, email, null, LoginFailure.UnknownUser, cancellationToken);
        }

        var wasLocked = await users.IsLockedOutAsync(user);
        var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            if (result.IsLockedOut)
            {
                // A locked account never checked the password: spend the time anyway.
                Burn(password);
            }

            var reason = result.IsNotAllowed ? LoginFailure.NotAllowed
                : wasLocked ? LoginFailure.Locked
                : LoginFailure.BadPassword;
            var answer = await FailedAsync(http, attempt, email, user, reason, cancellationToken);

            // The wrong guess that used up the last try: the lockout starts now.
            if (result.IsLockedOut && !wasLocked)
            {
                await audit.WriteAsync(
                    AuditActions.Lockout, user.Email ?? email, user.Id.ToString(), ClientAddress(http), cancellationToken: cancellationToken);
            }

            return answer;
        }

        // The right password for an account with no admin role is no sign-in.
        var roles = await users.GetRolesAsync(user);
        if (!roles.Any(role => AdminRoles.All.Contains(role)))
        {
            return await FailedAsync(http, attempt, email, user, LoginFailure.NoRole, cancellationToken);
        }

        await signIn.SignInAsync(user, isPersistent: false);
        await audit.WriteAsync(
            AuditActions.Login, user.Email ?? email, user.Id.ToString(), ClientAddress(http), cancellationToken: cancellationToken);

        // The antiforgery token is bound to the signed-in user: make the next one for the user who just signed in.
        http.User = await signIn.CreateUserPrincipalAsync(user);
        IssueToken(http);
        return Results.NoContent();
    }

    public async Task<IResult> LogoutAsync(HttpContext http, CancellationToken cancellationToken)
    {
        // A new security stamp ends every cookie this user holds, this one included: a copy of it is no use after sign-out.
        var user = await users.GetUserAsync(http.User);
        if (user is not null)
        {
            var stamp = await users.UpdateSecurityStampAsync(user);
            if (!stamp.Succeeded)
            {
                throw new InvalidOperationException("The security stamp could not be updated at sign-out.");
            }
        }

        await signIn.SignOutAsync();
        await audit.WriteAsync(
            AuditActions.Logout,
            user?.Email ?? AuditActions.Anonymous,
            user?.Id.ToString() ?? "",
            ClientAddress(http),
            cancellationToken: cancellationToken);

        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        IssueToken(http);
        return Results.NoContent();
    }

    public IResult Me(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var roles = http.User.FindAll(ClaimTypes.Role).Select(claim => claim.Value).Order(StringComparer.Ordinal).ToList();
        return Results.Json(new { email = http.User.FindFirstValue(ClaimTypes.Email), roles });
    }

    private void IssueToken(HttpContext http)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        http.Response.Cookies.Append(AdminCookies.RequestToken, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            IsEssential = true,
        });
        http.Response.Headers.CacheControl = "no-store";
    }

    private static Dictionary<string, string[]> Validate(LoginRequest input)
    {
        var errors = new Dictionary<string, string[]>();
        var email = input.Email?.Trim() ?? "";
        if (email.Length == 0)
        {
            errors["email"] = ["Enter your email address."];
        }
        else if (email.Length > MaxEmailLength || !new EmailAddressAttribute().IsValid(email))
        {
            errors["email"] = ["Enter a valid email address."];
        }

        if (string.IsNullOrEmpty(input.Password))
        {
            errors["password"] = ["Enter your password."];
        }
        else if (input.Password.Length > MaxLengthPasswordValidator.MaxLength)
        {
            errors["password"] = [$"A password has at most {MaxLengthPasswordValidator.MaxLength} characters."];
        }

        return errors;
    }

    private void Burn(string password) =>
        users.PasswordHasher.VerifyHashedPassword(Decoy.Value.User, Decoy.Value.Hash, password);

    // The one answer to every failure, one more against the address's count, and a row saying why.
    private async Task<IResult> FailedAsync(
        HttpContext http,
        LoginThrottle.Attempt attempt,
        string email,
        AppUser? user,
        string reason,
        CancellationToken cancellationToken)
    {
        attempt.Fail();
        await audit.WriteAsync(
            AuditActions.LoginFailed,
            user?.Email ?? email,
            user?.Id.ToString() ?? "",
            ClientAddress(http),
            new { reason },
            cancellationToken);
        return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: WrongCredentials);
    }

    // The address as it is, for the audit row; the throttle's bucket (an IPv6 /64) is for counting.
    private static string ClientAddress(HttpContext http) => http.GetClientIp().ToString();

    private sealed class TooManyFailuresResult(TimeSpan retryAfter) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) =>
            RateLimitPolicies.WriteTooManyRequestsAsync(httpContext, TooManyFailures, retryAfter).AsTask();
    }
}
