using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway;
using Platform.Telegram.Gateway.BotApi;
using Platform.Testing.Time;

namespace Platform.Telegram.IntegrationTests;

/// <summary>The adapter of the Bot API against a local server: every refusal has a name, and the token stays inside.</summary>
public sealed class BotApiUpdateSourceTests
{
    [Fact]
    public async Task AsksForWhatTheBridgeReadsAndConfirmsByTheOffset()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await FakeTelegramServer.StartAsync();
        using var source = Source(server);
        server.Post(1, 2);

        var first = await source.ReceiveAsync(null, ct);
        var rest = await source.ReceiveAsync(1002, ct);

        Assert.Equal([1001, 1002], first.Select(u => u.Id));
        Assert.Equal("Секретный текст 2", ((TelegramMessageReceived)Assert.Single(rest).Event!.Message).Text);
        Assert.Equal([1002], server.Unconfirmed);
        var request = server.Requests[0];
        Assert.False(request.ContainsKey("offset"));
        Assert.Equal((100, 30), (request["limit"]!.GetValue<int>(), request["timeout"]!.GetValue<int>()));
        Assert.Equal(
            ["message", "edited_message", "channel_post", "edited_channel_post", "my_chat_member"],
            request["allowed_updates"]!.AsArray().Select(k => k!.GetValue<string>()));
    }

    [Theory]
    [InlineData(429, """{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 17","parameters":{"retry_after":17}}""", "rate_limited", 17)]
    [InlineData(409, """{"ok":false,"error_code":409,"description":"Conflict: terminated by other getUpdates request"}""", "conflict", null)]
    [InlineData(401, """{"ok":false,"error_code":401,"description":"Unauthorized"}""", "unauthorized", null)]
    [InlineData(404, """{"ok":false,"error_code":404,"description":"Not Found"}""", "unauthorized", null)]
    [InlineData(502, "<html>Bad Gateway</html>", "refused", null)]
    [InlineData(200, "<html>blocked</html>", "bad_answer", null)]
    [InlineData(200, """{"ok":true,"result":[{"no":"number"}]}""", "bad_answer", null)]
    public async Task ARefusalIsNamed(int status, string body, string reason, int? retryAfter)
    {
        await using var server = await FakeTelegramServer.StartAsync();
        using var source = Source(server);
        server.Fail(status, body);

        var error = await Assert.ThrowsAsync<TelegramUnavailableException>(
            () => source.ReceiveAsync(null, TestContext.Current.CancellationToken));

        Assert.Equal((reason, retryAfter), (error.Reason, (int?)error.RetryAfter?.TotalSeconds));
    }

    [Fact]
    public async Task ASilentOrBrokenLineEndsTheRequest()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = TestClock.Create();
        await using var server = await FakeTelegramServer.StartAsync();
        using var source = Source(server, time);

        server.Cut();
        var cut = await Assert.ThrowsAsync<TelegramUnavailableException>(() => source.ReceiveAsync(null, ct));
        Assert.Equal("network", cut.Reason);

        server.Hang();
        var hanging = source.ReceiveAsync(null, ct);
        await Wait.UntilAsync(() => server.Requests.Count == 2, "the request arrives");
        Assert.False(hanging.IsCompleted);
        time.Advance(BotApiUpdateSource.Timeout);
        Assert.Equal("timeout", (await Assert.ThrowsAsync<TelegramUnavailableException>(() => hanging)).Reason);

        server.Hang();
        using var stop = new CancellationTokenSource();
        var stopped = source.ReceiveAsync(null, stop.Token);
        await Wait.UntilAsync(() => server.Requests.Count == 3, "the request arrives");
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
    }

    // The address of every request holds the token, and HttpClient puts addresses into spans.
    [Fact]
    public async Task NoTraceOfTheRequestExists()
    {
        var spans = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (spans)
                {
                    spans.Add(string.Join(' ', activity.TagObjects.Select(t => $"{t.Value}")));
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        var ct = TestContext.Current.CancellationToken;
        await using var server = await FakeTelegramServer.StartAsync();
        using var source = Source(server);
        using var plain = new HttpClient();

        await source.ReceiveAsync(null, ct);
        (await plain.GetAsync(new Uri($"{server.Url}/plain"), ct)).Dispose();

        lock (spans)
        {
            // Not vacuous: an ordinary client is seen. The spans of the test's own server have no full address.
            Assert.Contains(spans, s => s.Contains($"{server.Url}/plain", StringComparison.Ordinal));
            Assert.DoesNotContain(spans, s => s.Contains($"{server.Url}/bot", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("not a token")]
    [InlineData("123:abc/../x")]
    public void AWrongTokenIsRefusedWithoutShowingIt(string token)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [GatewaySettings.BotTokenKey] = token })
            .Build();

        var error = Assert.Throws<InvalidOperationException>(() => GatewaySettings.ReadBotApi(configuration));

        Assert.Contains(GatewaySettings.BotTokenKey, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(token, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://api.telegram.org", "https://api.telegram.org/bot1:a/getUpdates")]
    [InlineData("http://bot-api:8081/telegram/", "http://bot-api:8081/telegram/bot1:a/getUpdates")]
    public void TheAddressOfAMethodKeepsThePathOfTheServer(string url, string expected) =>
        Assert.Equal(expected, new BotApiOptions(new Uri(url), "1:a").Method("getUpdates").AbsoluteUri);

    private static BotApiUpdateSource Source(FakeTelegramServer server, TimeProvider? time = null) =>
        new(new BotApiOptions(new Uri(server.Url), FakeTelegramServer.Token), time ?? TestClock.Create());
}
