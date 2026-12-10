using Platform.Testing.Containers;

namespace Platform.Analytics.IntegrationTests;

/// <summary>E16-19: reading the analytics database for the statistics (ADR-0251), on a real ClickHouse.</summary>
public sealed class ClickHouseReaderTests(ClickHouseFixture clickHouse)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ParametersTravelApartFromTheQuery()
    {
        using var reader = Reader(await clickHouse.CreateDatabaseAsync());

        var rows = await reader.QueryAsync(
            "SELECT {text:String} AS text, {n:UInt32} + 1 AS n",
            new Dictionary<string, string> { ["text"] = "'; DROP TABLE x; --", ["n"] = "41" },
            Ct);

        var row = Assert.Single(rows);
        Assert.Equal("'; DROP TABLE x; --", row.GetProperty("text").GetString());
        Assert.Equal(42, row.GetProperty("n").GetInt64());
    }

    [Fact]
    public async Task ATableNoEventHasReachedReadsAsEmpty()
    {
        using var reader = Reader(await clickHouse.CreateDatabaseAsync());

        Assert.Empty(await reader.QueryAsync("SELECT * FROM view_events", new Dictionary<string, string>(), Ct));
    }

    [Fact]
    public async Task TheReaderCannotWrite()
    {
        var database = await clickHouse.CreateDatabaseAsync();
        using var reader = Reader(database);

        await Assert.ThrowsAsync<AnalyticsUnavailableException>(() => reader.QueryAsync(
            "CREATE TABLE t (x UInt8) ENGINE = Memory", new Dictionary<string, string>(), Ct));
        Assert.Equal("0", await clickHouse.QueryAsync(database, $"SELECT count() FROM system.tables WHERE database = '{database}'"));
    }

    [Fact]
    public async Task AnUnreachableDatabaseIsUnavailable()
    {
        using var reader = new ClickHouseReader(new ClickHouseOptions(
            new Uri("http://127.0.0.1:9/"), "platform", ClickHouseFixture.User, ClickHouseFixture.Password));

        await Assert.ThrowsAsync<AnalyticsUnavailableException>(() =>
            reader.QueryAsync("SELECT 1", new Dictionary<string, string>(), Ct));
    }

    private ClickHouseReader Reader(string database) =>
        new(new ClickHouseOptions(clickHouse.Url, database, ClickHouseFixture.User, ClickHouseFixture.Password));
}
