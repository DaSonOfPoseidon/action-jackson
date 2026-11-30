using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ActionJackson.Api.Tests.Admin;

// What the admin wiring must leave alone in the real Program. No database is touched: migration is off and
// the address is never connected to.
public class AdminWiringTests
{
    [Fact]
    public void Startup_does_not_read_the_data_protection_keys_from_the_database()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x");
            builder.UseSetting("Database:MigrateOnStartup", "false");
        });

        var registered = factory.Services.GetServices<IHostedService>().Select(service => service.GetType().Name).ToList();

        // A database that is down or hangs must not delay the start: /healthz reports it.
        Assert.DoesNotContain("DataProtectionHostedService", registered);
        Assert.NotEmpty(registered);
    }
}
