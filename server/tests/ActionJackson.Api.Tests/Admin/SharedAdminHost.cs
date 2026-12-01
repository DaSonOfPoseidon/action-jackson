using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// One database and one admin host for all the tests of a class. A host is a whole application (the container the checks run in
// has 1 GiB, and a test host that builds one per test of a large class runs out of it), and these tests need none of their own:
// each makes its own signed-in session with a client address of its own, and the host's clock is never moved. A class that moves
// the clock, or changes what the host is made of, builds its own AdminHost instead.
public sealed class SharedAdminHost : IAsyncLifetime
{
    public TestDatabase Database { get; } = new();

    internal AdminHost? Host { get; private set; }

    public async Task InitializeAsync()
    {
        await Database.InitializeAsync();

        // A skipped test (no database) never reaches the host, and the host cannot be made without one.
        if (TestDatabase.Server is not null)
        {
            Host = new AdminHost(Database);
        }
    }

    public async Task DisposeAsync()
    {
        Host?.Dispose();
        await Database.DisposeAsync();
    }
}
