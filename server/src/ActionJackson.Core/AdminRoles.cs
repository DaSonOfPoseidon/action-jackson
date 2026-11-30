namespace ActionJackson.Core;

// The roles of the admin site. These strings exist only here: policies, the seed, the CLI and the tests use the constants.
public static class AdminRoles
{
    public const string Admin = "admin";
    public const string SuperAdmin = "superadmin";

    public static IReadOnlyList<string> All { get; } = [Admin, SuperAdmin];
}
