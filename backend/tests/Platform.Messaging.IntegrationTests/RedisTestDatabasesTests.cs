using Platform.Testing.Containers;
using StackExchange.Redis;

namespace Platform.Messaging.IntegrationTests;

/// <summary>
/// Issue #474 (ADR-0008): the test Redis has more numbered databases than the 16 of a default server, so one test
/// assembly can have more than 15 test classes with a database of their own, and each still sees only its own keys.
/// </summary>
public sealed class RedisTestDatabasesTests(RedisFixture redis)
{
    /// <summary>More than the 15 databases a default Redis leaves to tests.</summary>
    private const int _classes = 20;

    [Fact]
    public async Task MoreThanFifteenClassesGetDatabasesThatDoNotSeeEachOthersKeys()
    {
        var databases = Enumerable.Range(0, _classes).Select(_ => redis.CreateDatabase()).ToList();

        var connections = new List<ConnectionMultiplexer>();
        try
        {
            foreach (var database in databases)
            {
                connections.Add(await ConnectionMultiplexer.ConnectAsync(database));
            }

            for (var i = 0; i < _classes; i++)
            {
                await connections[i].GetDatabase().StringSetAsync("shared-key", $"class {i}");
            }

            for (var i = 0; i < _classes; i++)
            {
                Assert.Equal($"class {i}", (string?)await connections[i].GetDatabase().StringGetAsync("shared-key"));
            }

            await RedisFixture.FlushAsync(databases[0]);
            Assert.False(await connections[0].GetDatabase().KeyExistsAsync("shared-key"));
            Assert.True(await connections[^1].GetDatabase().KeyExistsAsync("shared-key"));
        }
        finally
        {
            foreach (var connection in connections)
            {
                await connection.DisposeAsync();
            }
        }
    }
}
