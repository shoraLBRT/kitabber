using Npgsql;
using Platform.Testing.Containers;

namespace Platform.Persistence.IntegrationTests;

/// <summary>
/// #450: every test class has a database and a pool of its own on one server, so the classes that start last in a big
/// assembly failed as a whole when the server ran out of connections ("53300: sorry, too many clients already").
/// </summary>
public sealed class PostgresTestServerTests(PostgresFixture postgres)
{
    [Fact]
    public async Task ServerHoldsMoreConnectionsThanThe100OfADefaultOne()
    {
        var ct = TestContext.Current.CancellationToken;
        // Two databases: one pool holds at most 100 connections.
        string[] databases = [await postgres.CreateDatabaseAsync(), await postgres.CreateDatabaseAsync()];
        var open = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < 120; i++)
            {
                var connection = new NpgsqlConnection(databases[i % databases.Length]);
                open.Add(connection);
                await connection.OpenAsync(ct);
            }

            await using var count = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = ANY($1)", open[0])
            {
                Parameters = { new() { Value = databases.Select(d => new NpgsqlConnectionStringBuilder(d).Database!).ToArray() } },
            };
            Assert.Equal(120L, await count.ExecuteScalarAsync(ct));
        }
        finally
        {
            foreach (var connection in open)
            {
                await connection.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task IdleConnectionsOfAFinishedClassAreClosedWithinSeconds()
    {
        string[] databases = [await postgres.CreateDatabaseAsync(), await postgres.CreateMigratedDatabaseAsync()];

        Assert.All(databases, database =>
        {
            var settings = new NpgsqlConnectionStringBuilder(database);
            Assert.InRange(settings.ConnectionIdleLifetime, 1, 30);
            Assert.InRange(settings.ConnectionPruningInterval, 1, settings.ConnectionIdleLifetime);
        });
    }
}
