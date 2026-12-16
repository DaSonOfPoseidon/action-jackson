using ActionJackson.Edge.Offline;
using ActionJackson.Edge.Platform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ActionJackson.Edge.Tests;

public sealed class EdgeDatabaseTests : IDisposable
{
    private readonly DataDir data = new();

    public void Dispose() => data.Dispose();

    private EdgeDatabase Open() =>
        new(
            EdgeSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Edge:Key"] = new string('k', 32),
                ["Edge:ApiUrl"] = "http://127.0.0.1:9",
                ["Edge:DataDir"] = data.Path,
            }).Build()),
            NullLogger<EdgeDatabase>.Instance);

    private static long Synchronous(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA synchronous";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    [Fact]
    public void A_durable_connection_syncs_the_log_on_every_commit()
    {
        var database = Open();

        // 2 is FULL. It is set whatever the SQLite build's own default is: in WAL a lower level can lose a transaction that was
        // committed when the power goes.
        using var durable = database.Open(durable: true);
        Assert.Equal(2, Synchronous(durable));

        // A connection that asked for less is not the queue's: the level is the connection's, never the file's.
        using var lower = database.Open();
        using (var command = lower.CreateCommand())
        {
            command.CommandText = "PRAGMA synchronous=NORMAL";
            command.ExecuteNonQuery();
        }

        Assert.Equal(1, Synchronous(lower));
        using var again = database.Open(durable: true);
        Assert.Equal(2, Synchronous(again));
    }

    [Fact]
    public void A_folder_with_a_database_is_persistent_and_a_damaged_file_is_not()
    {
        Assert.True(Open().Persistent);
        File.WriteAllText(Path.Combine(data.Path, EdgeDatabase.FileName), new string('x', 4096));

        Assert.False(Open().Persistent);
    }
}
