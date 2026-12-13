using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Platform.Modules.Posts;
using Platform.Testing.Containers;

namespace Platform.Analytics.IntegrationTests;

/// <summary>E16-18: the events of views in a real ClickHouse: the schema, the delivery and its repeat (ADR-0234).</summary>
public sealed partial class ClickHouseSinkTests(ClickHouseFixture clickHouse)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ViewEventsArriveWithTheirColumns()
    {
        var database = await clickHouse.CreateDatabaseAsync();
        using var sink = Sink(database);
        await using var host = new AnalyticsHost(sink);
        var at = DateTimeOffset.UtcNow;
        var open = ViewEventRow.Create(ViewEvents.Open, Guid.CreateVersion7(), Guid.CreateVersion7(), at);
        var impression = ViewEventRow.Create(ViewEvents.Impression, open.PostId, open.BlogId, at);
        await host.Events.AppendAsync(ViewEvents.Stream, "first", [open, impression], Ct);

        Assert.True(await host.DeliverAsync(Ct));

        var rows = await clickHouse.QueryAsync(
            database, "SELECT kind, event_id, post_id, blog_id, toUnixTimestamp(hour) FROM view_events ORDER BY kind");
        var hour = new DateTimeOffset(open.Hour).ToUnixTimeSeconds();
        Assert.Equal(
            $"impression\t{impression.EventId}\t{open.PostId}\t{open.BlogId}\t{hour}\n" +
            $"open\t{open.EventId}\t{open.PostId}\t{open.BlogId}\t{hour}",
            rows);
        Assert.Equal(0, at.UtcDateTime.Hour - open.Hour.Hour);
        Assert.Equal((0, 0), (open.Hour.Minute, open.Hour.Second));
    }

    [Fact]
    public async Task ABatchSentAgainAfterALostAnswerIsNotDoubled()
    {
        var database = await clickHouse.CreateDatabaseAsync();
        using var real = Sink(database);
        var sink = new FaultySink(real) { LosesAnswers = true };
        await using var host = new AnalyticsHost(sink);
        // Two months, so the insert makes two parts and both must be recognised.
        var now = DateTimeOffset.UtcNow;
        await host.Events.AppendAsync(
            ViewEvents.Stream,
            "first",
            [.. AnalyticsDeliveryTests.Rows(3, now), .. AnalyticsDeliveryTests.Rows(4, now.AddDays(-40))],
            Ct);

        Assert.False(await host.DeliverAsync(Ct));
        Assert.Equal("7", await clickHouse.QueryAsync(database, "SELECT count() FROM view_events"));

        sink.LosesAnswers = false;
        host.Time.Advance(AnalyticsDelivery.Lease + TimeSpan.FromSeconds(1));
        Assert.True(await host.DeliverAsync(Ct));
        Assert.Equal(2, sink.Calls);

        // A new process applies the schema again, over the rows that are there.
        using var restarted = Sink(database);
        await restarted.InsertAsync(ViewEvents.Stream, "next", [Json(Guid.NewGuid())], Ct);

        // Without FINAL: the table refused the repeat itself, no merge was needed to drop it.
        Assert.Equal("8", await clickHouse.QueryAsync(database, "SELECT count() FROM view_events"));
    }

    [Fact]
    public async Task AnEventThatCameTwiceIsCountedOnceWithFinal()
    {
        // The second line of defence: the repeat came after the table forgot the token.
        var database = await clickHouse.CreateDatabaseAsync();
        using var sink = Sink(database);
        var row = Json(Guid.NewGuid());
        await sink.InsertAsync(ViewEvents.Stream, "a", [row], Ct);
        await sink.InsertAsync(ViewEvents.Stream, "b", [row], Ct);

        Assert.Equal("1", await clickHouse.QueryAsync(database, "SELECT count() FROM view_events FINAL"));
    }

    [Fact]
    public async Task EventsSurviveAnUnreachableServerAndADroppedTable()
    {
        var database = await clickHouse.CreateDatabaseAsync();
        using var sink = Sink(database);
        using var unreachable = new ClickHouseSink(new ClickHouseOptions(
            ClosedPort(), database, ClickHouseFixture.User, ClickHouseFixture.Password));
        await Assert.ThrowsAsync<HttpRequestException>(
            () => unreachable.InsertAsync(ViewEvents.Stream, "a", [Json(Guid.NewGuid())], Ct));

        await using var host = new AnalyticsHost(sink);
        await host.Events.AppendAsync(ViewEvents.Stream, "first", AnalyticsDeliveryTests.Rows(1), Ct);
        Assert.True(await host.DeliverAsync(Ct));
        await clickHouse.QueryAsync(database, "DROP TABLE view_events SYNC");
        await host.Events.AppendAsync(ViewEvents.Stream, "second", AnalyticsDeliveryTests.Rows(2), Ct);
        Assert.False(await host.DeliverAsync(Ct));
        host.Time.Advance(AnalyticsDelivery.Lease + TimeSpan.FromSeconds(1));
        Assert.True(await host.DeliverAsync(Ct));

        Assert.Equal("2", await clickHouse.QueryAsync(database, "SELECT count() FROM view_events"));
    }

    [Fact]
    public async Task MalformedRowsAreDroppedAndDoNotHoldTheOthers()
    {
        var database = await clickHouse.CreateDatabaseAsync();
        using var sink = Sink(database);
        await using var host = new AnalyticsHost(sink);
        await host.Events.AppendAsync(ViewEvents.Stream, "bad", new[] { new { Kind = "liked", PostId = "not an id" } }, Ct);
        Assert.True(await host.DeliverAsync(Ct));
        await host.Events.AppendAsync(ViewEvents.Stream, "good", AnalyticsDeliveryTests.Rows(1), Ct);
        Assert.True(await host.DeliverAsync(Ct));

        Assert.Equal(1, host.Metric(AnalyticsMetrics.DroppedName));
        Assert.Equal("1", await clickHouse.QueryAsync(database, "SELECT count() FROM view_events"));
    }

    [Fact]
    public async Task AWrongPasswordIsRetriedNotDropped()
    {
        var database = await clickHouse.CreateDatabaseAsync();
        using var sink = new ClickHouseSink(new ClickHouseOptions(clickHouse.Url, database, ClickHouseFixture.User, "wrong"));
        await using var host = new AnalyticsHost(sink);
        await host.Events.AppendAsync(ViewEvents.Stream, "first", AnalyticsDeliveryTests.Rows(1), Ct);

        Assert.False(await host.DeliverAsync(Ct));

        Assert.Equal(0, host.Metric(AnalyticsMetrics.DroppedName));
    }

    [Fact]
    public async Task TheDocumentDescribesTheSchema()
    {
        var database = await clickHouse.CreateDatabaseAsync();
        using var sink = Sink(database);
        await sink.InsertAsync(ViewEvents.Stream, "a", [Json(Guid.NewGuid())], Ct);

        var columns = await clickHouse.QueryAsync(
            database, $"SELECT name, type FROM system.columns WHERE database = '{database}' ORDER BY position FORMAT TSVRaw");
        var document = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "docs", "ANALYTICS.md"), Ct);
        var section = Section(document, "view_events");
        var described = ColumnRow().Matches(section).Select(m => $"{m.Groups[1].Value}\t{m.Groups[2].Value}");
        Assert.Equal(columns.Split('\n'), described);

        var engine = await clickHouse.QueryAsync(
            database, $"SELECT engine_full FROM system.tables WHERE database = '{database}' FORMAT TSVRaw");
        Assert.Contains("TTL hour + toIntervalMonth(24)", engine, StringComparison.Ordinal);
        Assert.Contains("24 месяца", section, StringComparison.Ordinal);
    }

    /// <summary>The section of the document about <paramref name="table"/>, up to the next one.</summary>
    private static string Section(string document, string table)
    {
        var start = document.IndexOf($"## `{table}`", StringComparison.Ordinal);
        var end = document.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return end < 0 ? document[start..] : document[start..end];
    }

    private ClickHouseSink Sink(string database) =>
        new(new ClickHouseOptions(clickHouse.Url, database, ClickHouseFixture.User, ClickHouseFixture.Password));

    private static string Json(Guid id) =>
        $$"""{"event_id":"{{id}}","kind":"open","post_id":"{{id}}","blog_id":"{{id}}","hour":"{{DateTime.UtcNow:yyyy-MM-dd'T'HH':00:00Z'}}"}""";

    private static Uri ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "compose.yaml")))
        {
            dir = dir.Parent;
        }

        return dir.FullName;
    }

    // A row of the table of columns: | `name` | `type` | …
    [GeneratedRegex(@"^\| `([a-z_]+)` \| `([^`]+)` \|", RegexOptions.Multiline)]
    private static partial Regex ColumnRow();
}
