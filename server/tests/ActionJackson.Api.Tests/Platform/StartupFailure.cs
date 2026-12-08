using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ActionJackson.Api.Tests.Platform;

// Starts a plain generic host with only the services a test registers, and returns what stopped it.
//
// A test of "a bad setting stops startup" must not go through WebApplicationFactory: its DeferredHost resolves
// IHostApplicationLifetime from the host's services on the test thread while the app's entry point runs app.Run() on
// another thread, and when the start fails (ValidateOnStart, a hosted service) Run disposes the provider. The test
// thread then sometimes gets "Cannot access a disposed object" in place of the real exception (issue #74). The deployed
// Program has no such race: its Run throws the validation exception itself. Here the start is awaited directly.
internal static class StartupFailure
{
    public static async Task<Exception> OfAsync(
        Action<IServiceCollection> register,
        IReadOnlyDictionary<string, string?>? settings = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
        register(builder.Services);

        using var host = builder.Build();
        try
        {
            await host.StartAsync();
        }
        catch (Exception e)
        {
            return e;
        }

        await host.StopAsync();
        throw new Xunit.Sdk.XunitException("The host started; a bad setting should have stopped it.");
    }

    // Every message of the exception, its inner exceptions and the inner exceptions of an AggregateException.
    public static string Messages(Exception exception)
    {
        var text = new System.Text.StringBuilder();
        Walk(exception, text);
        return text.ToString();
    }

    private static void Walk(Exception? exception, System.Text.StringBuilder text)
    {
        if (exception is null)
        {
            return;
        }

        text.AppendLine(exception.Message);
        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                Walk(inner, text);
            }
        }

        Walk(exception.InnerException, text);
    }
}
