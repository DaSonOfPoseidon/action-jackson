using System.Net;
using ActionJackson.Api.Admin;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ActionJackson.Api.Tests.Admin;

// A console a test drives: the answers to the prompts are given up front, and everything the command prints is kept.
internal sealed class FakeConsole(bool redirected = false, params string?[] answers) : IAdminConsole
{
    private readonly Queue<string?> answers = new(answers);

    public bool IsInputRedirected { get; } = redirected;

    public List<string> Output { get; } = [];

    public List<string> Prompts { get; } = [];

    public string? ReadPassword(string prompt)
    {
        Prompts.Add(prompt);
        return answers.Count > 0 ? answers.Dequeue() : null;
    }

    public string? ReadLine() => answers.Count > 0 ? answers.Dequeue() : null;

    public void Out(string line) => Output.Add(line);

    public void Error(string line) => Output.Add(line);

    public string AllOutput => string.Join("\n", Output.Concat(Prompts));
}

// The create-admin command against a migrated test database. Every test uses an email of its own.
public class CreateAdminCommandTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private const string Password = "a long enough passphrase 42";

    private static string NewEmail() => $"cli-{Guid.NewGuid():N}@example.com";

    private Task<int> Run(FakeConsole console, params string[] args) =>
        CreateAdminCommand.RunAsync(["--create-admin", .. args], console, database.ConnectionString);

    private ServiceProvider Identity() =>
        new ServiceCollection()
            .AddLogging()
            .AddActionJacksonData(database.ConnectionString)
            .AddAdminIdentity().Services
            .BuildServiceProvider();

    private async Task<(AppUser? User, IList<string> Roles, bool PasswordOk)> Find(string email, string password)
    {
        await using var provider = Identity();
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByEmailAsync(email);
        return user is null
            ? (null, [], false)
            : (user, await users.GetRolesAsync(user), await users.CheckPasswordAsync(user, password));
    }

    private async Task<List<AuditLogEntry>> Audit(string email)
    {
        await using var core = database.Core();
        return await core.AuditLog.Where(row => row.Actor == email).ToListAsync();
    }

    [DbFact]
    public async Task Two_matching_prompts_create_a_confirmed_superadmin_and_one_audit_row()
    {
        var email = NewEmail();
        var console = new FakeConsole(false, Password, Password);

        var exit = await Run(console, "--email", email);

        Assert.Equal(0, exit);
        var (user, roles, ok) = await Find(email, Password);
        Assert.NotNull(user);
        Assert.True(user!.EmailConfirmed);
        Assert.Equal(email, user.UserName);
        Assert.Equal([AdminRoles.SuperAdmin], roles);
        Assert.True(ok);
        Assert.Equal(2, console.Prompts.Count);

        var row = Assert.Single(await Audit(email));
        Assert.Equal(AuditActions.CreateAdmin, row.Action);
        Assert.Equal("user", row.EntityType);
        Assert.Equal(user.Id.ToString(), row.EntityId);
        Assert.Null(row.Site);
        Assert.Contains(AdminRoles.SuperAdmin, row.Data, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, row.Data + row.Actor + row.Ip, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, console.AllOutput, StringComparison.Ordinal);
        Assert.Contains(email, console.AllOutput, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task The_role_option_picks_admin()
    {
        var email = NewEmail();

        var exit = await Run(new FakeConsole(false, Password, Password), "--email", email, "--role", "admin");

        Assert.Equal(0, exit);
        Assert.Equal([AdminRoles.Admin], (await Find(email, Password)).Roles);
    }

    [DbFact]
    public async Task A_password_on_stdin_is_one_line_with_the_line_ending_trimmed()
    {
        var email = NewEmail();
        var console = new FakeConsole(true, Password + "\r");

        var exit = await Run(console, "--email", email, "--password-stdin");

        Assert.Equal(0, exit);
        Assert.True((await Find(email, Password)).PasswordOk);
        Assert.Empty(console.Prompts);
        Assert.DoesNotContain(Password, console.AllOutput, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task The_created_admin_can_sign_in_through_the_api()
    {
        var email = NewEmail();
        Assert.Equal(0, await Run(new FakeConsole(false, Password, Password), "--email", email));
        using var host = new AdminHost(database);
        var session = host.NewSession();

        using var login = await session.SignIn(email, Password);
        using var me = await session.Get("/api/admin/auth/me");

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(["superadmin"], (await AdminSession.Json(me)).GetProperty("roles").EnumerateArray().Select(role => role.GetString()));
    }

    [DbFact]
    public async Task Prompts_that_do_not_match_create_nothing_and_exit_1()
    {
        var email = NewEmail();
        var console = new FakeConsole(false, Password, Password + "x");

        var exit = await Run(console, "--email", email);

        Assert.Equal(1, exit);
        Assert.Null((await Find(email, Password)).User);
        Assert.Empty(await Audit(email));
        Assert.Contains("do not match", console.AllOutput, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, console.AllOutput, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task A_short_password_exits_1_with_identitys_message_and_creates_nothing()
    {
        var email = NewEmail();
        var console = new FakeConsole(false, "short pw", "short pw");

        var exit = await Run(console, "--email", email);

        Assert.Equal(1, exit);
        Assert.Contains("at least 12", console.AllOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("short pw", console.AllOutput, StringComparison.Ordinal);
        Assert.Null((await Find(email, "short pw")).User);
        Assert.Empty(await Audit(email));
    }

    [DbFact]
    public async Task A_password_too_long_to_sign_in_with_is_refused_here_too()
    {
        var email = NewEmail();
        var longPassword = new string('p', 129);

        var exit = await Run(new FakeConsole(true, longPassword), "--email", email, "--password-stdin");

        Assert.Equal(1, exit);
        Assert.Null((await Find(email, longPassword)).User);
    }

    [DbFact]
    public async Task An_existing_email_exits_3_and_changes_nothing()
    {
        var email = NewEmail();
        Assert.Equal(0, await Run(new FakeConsole(false, Password, Password), "--email", email, "--role", "admin"));
        var other = "another long passphrase 99";
        var console = new FakeConsole(false, other, other);

        var exit = await Run(console, "--email", email.ToUpperInvariant());

        Assert.Equal(3, exit);
        var (user, roles, original) = await Find(email, Password);
        Assert.NotNull(user);
        Assert.Equal([AdminRoles.Admin], roles);
        Assert.True(original);
        Assert.False((await Find(email, other)).PasswordOk);
        Assert.Single(await Audit(email));
        Assert.Empty(console.Prompts);
        Assert.Contains("already exists", console.AllOutput, StringComparison.Ordinal);
    }

    [DbTheory]
    [InlineData("--role", "root")]
    [InlineData("--role", "")]
    [InlineData("--role", "SUPERADMIN ")]
    public async Task An_unknown_role_is_a_usage_error_and_nothing_is_asked(string flag, string value)
    {
        var console = new FakeConsole(false, Password, Password);

        var exit = await Run(console, "--email", NewEmail(), flag, value);

        Assert.Equal(2, exit);
        Assert.Empty(console.Prompts);
    }

    // The arguments after --create-admin, joined with |.
    [DbTheory]
    [InlineData("")]
    [InlineData("--email")]
    [InlineData("--email|")]
    [InlineData("--email|--role|admin")]
    [InlineData("--role|admin")]
    [InlineData("--email|a@example.com|--email|b@example.com")]
    [InlineData("--email|a@example.com|--role|admin|--role|admin")]
    [InlineData("--email|a@example.com|--password-stdin|--password-stdin")]
    [InlineData("--email|a@example.com|--password|hunter2hunter2")]
    [InlineData("--email|a@example.com|stray")]
    [InlineData("--create-admin|--email|a@example.com")]
    public async Task Missing_repeated_or_unknown_options_are_usage_errors_that_ask_for_nothing(string joined)
    {
        var console = new FakeConsole(false, Password, Password);

        var exit = await Run(console, joined.Length == 0 ? [] : joined.Split('|'));

        Assert.Equal(2, exit);
        Assert.Empty(console.Prompts);
        Assert.Contains("--create-admin --email", console.AllOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2hunter2", console.AllOutput, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task Redirected_stdin_without_the_password_flag_is_a_usage_error()
    {
        var email = NewEmail();
        var console = new FakeConsole(true, Password);

        var exit = await Run(console, "--email", email);

        Assert.Equal(2, exit);
        Assert.Null((await Find(email, Password)).User);
        Assert.Contains("--password-stdin", console.AllOutput, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task The_password_flag_on_a_terminal_is_a_usage_error_because_it_would_be_echoed()
    {
        var email = NewEmail();

        var exit = await Run(new FakeConsole(false, Password), "--email", email, "--password-stdin");

        Assert.Equal(2, exit);
        Assert.Null((await Find(email, Password)).User);
    }

    [DbFact]
    public async Task A_stdin_that_ends_before_a_password_exits_1()
    {
        var email = NewEmail();

        var exit = await Run(new FakeConsole(true), "--email", email, "--password-stdin");

        Assert.Equal(1, exit);
        Assert.Null((await Find(email, Password)).User);
    }

    [Fact]
    public async Task No_connection_string_exits_1_and_names_the_setting()
    {
        var console = new FakeConsole(false, Password, Password);
        var previous = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        Environment.SetEnvironmentVariable("ConnectionStrings__Postgres", null);
        try
        {
            var exit = await CreateAdminCommand.RunAsync(["--create-admin", "--email", NewEmail()], console);

            Assert.Equal(1, exit);
            Assert.Contains("ConnectionStrings__Postgres", console.AllOutput, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__Postgres", previous);
        }
    }

    [Fact]
    public async Task A_database_that_cannot_be_reached_exits_1_without_the_connection_string_in_the_output()
    {
        var console = new FakeConsole(false, Password, Password);
        const string unreachable = "Host=127.0.0.1;Port=1;Username=x;Password=s3cr3t-db-pass;Database=x;Timeout=2";

        var exit = await CreateAdminCommand.RunAsync(["--create-admin", "--email", NewEmail()], console, unreachable);

        Assert.Equal(1, exit);
        Assert.Contains("could not be reached", console.AllOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t-db-pass", console.AllOutput, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, console.AllOutput, StringComparison.Ordinal);
    }
}

// A database nobody has migrated: the command refuses and, above all, does not migrate it.
public class CreateAdminCommandUnmigratedTests(EmptyTestDatabase database) : IClassFixture<EmptyTestDatabase>
{
    [DbFact]
    public async Task It_refuses_with_a_clear_message_and_does_not_migrate()
    {
        var console = new FakeConsole(false, "a long enough passphrase 42", "a long enough passphrase 42");

        var exit = await CreateAdminCommand.RunAsync(
            ["--create-admin", "--email", "nobody@example.com"], console, database.ConnectionString);

        Assert.Equal(1, exit);
        Assert.Contains("not migrated", console.AllOutput, StringComparison.Ordinal);
        Assert.Empty(console.Prompts);

        await using var connection = await database.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'core'", connection);
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }
}

// Its own database: it deletes the seeded roles.
public class CreateAdminCommandRolesTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [DbFact]
    public async Task Missing_roles_are_refused_before_anything_is_asked_or_created()
    {
        await using (var core = database.Core())
        {
            await core.Roles.ExecuteDeleteAsync();
        }

        var console = new FakeConsole(false, "a long enough passphrase 42", "a long enough passphrase 42");

        var exit = await CreateAdminCommand.RunAsync(
            ["--create-admin", "--email", "nobody@example.com"], console, database.ConnectionString);

        Assert.Equal(1, exit);
        Assert.Contains("roles", console.AllOutput, StringComparison.Ordinal);
        Assert.Empty(console.Prompts);
        await using var read = database.Core();
        Assert.Equal(0, await read.Users.CountAsync());
    }
}
