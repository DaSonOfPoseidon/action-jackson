namespace ActionJackson.Api.Admin;

// The names of the authorization policies and the antiforgery names, in one place.
public static class AdminPolicies
{
    // Signed in, and in the admin or the superadmin role. Every /api/admin endpoint but the two sign-in ones.
    public const string Admin = "Admin";

    // Signed in, and in the superadmin role. Defined now for the endpoints that manage other admins.
    public const string SuperAdmin = "SuperAdmin";
}

// The cookie and header names of the admin site's session. The Angular admin app reads XSRF-TOKEN and sends
// it back as X-XSRF-TOKEN, which is what its HttpClient does by default.
public static class AdminCookies
{
    public const string Auth = "__Host-aj-admin";
    public const string Antiforgery = "__Host-aj-af";
    public const string RequestToken = "XSRF-TOKEN";
    public const string RequestTokenHeader = "X-XSRF-TOKEN";
}
