using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ActionJackson.Api.Admin;

// What the command needs of a console, so a test can drive it without a terminal.
public interface IAdminConsole
{
    // True when stdin is a pipe or a file: a prompt without echo is then impossible.
    bool IsInputRedirected { get; }

    // Asks for a secret on a terminal and reads it without echoing it. Null when the input ends.
    string? ReadPassword(string prompt);

    // One line of stdin, without its line ending. Null when the input ends.
    string? ReadLine();

    void Out(string line);

    void Error(string line);
}

// The real console. Prompts go to stderr, so a redirected stdout never holds one.
internal sealed class SystemAdminConsole : IAdminConsole
{
    public bool IsInputRedirected => Console.IsInputRedirected;

    public string? ReadPassword(string prompt)
    {
        Console.Error.Write(prompt);
        var typed = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                return typed.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0)
                {
                    typed.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
            }
        }
    }

    public string? ReadLine() => Console.In.ReadLine();

    public void Out(string line) => Console.Out.WriteLine(line);

    public void Error(string line) => Console.Error.WriteLine(line);
}

// `--create-admin --email <email> [--role admin|superadmin] [--password-stdin]`: makes an admin account from the
// command line, since no endpoint may make the first one. The password is read from a terminal (twice, not
// echoed) or from one line of stdin, never from an argument or the environment, and it is never printed or stored
// anywhere but Identity's hash. It needs a database that is already migrated and seeded, and never migrates one.
public static class CreateAdminCommand
{
    public const string Flag = "--create-admin";

    public const int Created = 0;

    // The input is wrong: the passwords differ, Identity refused the password or the email, nothing to read, the database is not ready.
    public const int Invalid = 1;
    public const int Usage = 2;
    public const int AlreadyExists = 3;

    internal const string UsageText =
        $"Usage: {Flag} --email <email> [--role {AdminRoles.Admin}|{AdminRoles.SuperAdmin}] [--password-stdin]";

    private const string PasswordStdinFlag = "--password-stdin";

    public static async Task<int> RunAsync(string[] args, IAdminConsole console, string? connectionString = null)
    {
        if (!TryParse(args, console, out var email, out var role, out var passwordFromStdin))
        {
            return Usage;
        }

        // A password typed at a terminal is not echoed; one piped in must be asked for. A pipe with no flag
        // would have nothing to read it from, and the flag on a terminal would echo it.
        if (console.IsInputRedirected && !passwordFromStdin)
        {
            console.Error($"Standard input is not a terminal, so there is nowhere to prompt for the password. Add {PasswordStdinFlag} and pipe it in.");
            return Usage;
        }

        if (!console.IsInputRedirected && passwordFromStdin)
        {
            console.Error($"{PasswordStdinFlag} reads the password from a pipe, and standard input is a terminal that would show it. Pipe it in, or leave the option out to be prompted.");
            return Usage;
        }

        connectionString ??= new ConfigurationBuilder().AddEnvironmentVariables().Build().GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            console.Error("ConnectionStrings__Postgres is not set. Set it in the environment; there is no default.");
            return Invalid;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.AddActionJacksonData(connectionString);
        services.AddAdminIdentity();
        services.AddScoped<AdminAudit>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        try
        {
            if (!await IsReadyAsync(core, roles, role, console))
            {
                return Invalid;
            }

            if (await users.FindByEmailAsync(email) is not null)
            {
                console.Error($"A user with the email {email} already exists. Nothing was changed.");
                return AlreadyExists;
            }

            var password = ReadPassword(console, passwordFromStdin);
            if (password is null)
            {
                return Invalid;
            }

            return await CreateAsync(scope.ServiceProvider, core, users, console, email, role, password);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The type only: a driver's message can carry connection details.
            console.Error($"The database could not be reached or answered with an error ({e.GetType().Name}). Nothing was created.");
            return Invalid;
        }
    }

    private static async Task<bool> IsReadyAsync(CoreDbContext core, RoleManager<IdentityRole<Guid>> roles, string role, IAdminConsole console)
    {
        // Never migrates: a database nobody has migrated is a mistake to report, not to fix from here.
        var applied = await core.Database.GetAppliedMigrationsAsync();
        var pending = await core.Database.GetPendingMigrationsAsync();
        if (!applied.Any() || pending.Any())
        {
            console.Error("The database is not migrated. Start the API once (it migrates when it starts), then run this again.");
            return false;
        }

        if (!await roles.RoleExistsAsync(role))
        {
            console.Error("The admin roles are missing from the database. Start the API once (it seeds them when it starts), then run this again.");
            return false;
        }

        return true;
    }

    private static string? ReadPassword(IAdminConsole console, bool fromStdin)
    {
        if (fromStdin)
        {
            var line = console.ReadLine()?.TrimEnd('\r', '\n');
            if (line is null)
            {
                console.Error("No password was given on standard input.");
            }

            return line;
        }

        var first = console.ReadPassword("Password: ");
        var second = first is null ? null : console.ReadPassword("Password again: ");
        if (first is null || second is null)
        {
            console.Error("No password was entered. Nothing was created.");
            return null;
        }

        if (!string.Equals(first, second, StringComparison.Ordinal))
        {
            console.Error("The two passwords do not match. Nothing was created.");
            return null;
        }

        return first;
    }

    // The account, its role and its audit row, in one transaction: all of them or none.
    private static async Task<int> CreateAsync(
        IServiceProvider services,
        CoreDbContext core,
        UserManager<AppUser> users,
        IAdminConsole console,
        string email,
        string role,
        string password)
    {
        await using var transaction = await core.Database.BeginTransactionAsync();

        var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            if (created.Errors.Any(error => error.Code is "DuplicateUserName" or "DuplicateEmail"))
            {
                console.Error($"A user with the email {email} already exists. Nothing was changed.");
                return AlreadyExists;
            }

            return Refuse(console, created);
        }

        var added = await users.AddToRoleAsync(user, role);
        if (!added.Succeeded)
        {
            return Refuse(console, added);
        }

        await services.GetRequiredService<AdminAudit>().WriteAsync(
            AuditActions.CreateAdmin, email, user.Id.ToString(), AuditActions.CommandLine, new { role });
        await transaction.CommitAsync();

        console.Out($"Created {role} {email}.");
        return Created;
    }

    // Identity's descriptions, one per line. They name the rule, never the password.
    private static int Refuse(IAdminConsole console, IdentityResult result)
    {
        foreach (var error in result.Errors)
        {
            console.Error(error.Description);
        }

        console.Error("Nothing was created.");
        return Invalid;
    }

    private static bool TryParse(string[] args, IAdminConsole console, out string email, out string role, out bool passwordFromStdin)
    {
        email = "";
        role = AdminRoles.SuperAdmin;
        passwordFromStdin = false;

        var seenFlag = false;
        var seenEmail = false;
        var seenRole = false;
        var seenStdin = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case Flag when !seenFlag:
                    seenFlag = true;
                    break;
                case "--email" when !seenEmail && TryValue(args, ref i, out var value):
                    seenEmail = true;
                    email = value;
                    break;
                case "--role" when !seenRole && TryValue(args, ref i, out var named):
                    seenRole = true;
                    var match = AdminRoles.All.FirstOrDefault(known => string.Equals(known, named, StringComparison.OrdinalIgnoreCase));
                    if (match is null)
                    {
                        return Reject(console, $"Unknown role. The roles are {string.Join(" and ", AdminRoles.All)}.");
                    }

                    role = match;
                    break;
                case PasswordStdinFlag when !seenStdin:
                    seenStdin = true;
                    passwordFromStdin = true;
                    break;
                default:
                    // The option's name only: whatever follows it may be a password typed in the wrong place.
                    return Reject(console, args[i].StartsWith("--", StringComparison.Ordinal)
                        ? $"Unknown, repeated or incomplete option {args[i]}."
                        : "Unexpected argument.");
            }
        }

        return email.Length > 0 || Reject(console, "--email is required.");
    }

    // The value after an option, which must exist, be non-empty and not itself be an option.
    private static bool TryValue(string[] args, ref int i, out string value)
    {
        value = "";
        if (i + 1 >= args.Length || args[i + 1].Length == 0 || args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        value = args[++i];
        return true;
    }

    private static bool Reject(IAdminConsole console, string message)
    {
        console.Error(message);
        console.Error(UsageText);
        return false;
    }
}
