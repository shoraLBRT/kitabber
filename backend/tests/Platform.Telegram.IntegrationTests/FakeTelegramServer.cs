using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Platform.Telegram.Gateway.Fake;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// A local HTTP server that answers <c>getUpdates</c> as the Bot API is documented to: it keeps an update until an offset
/// above its number confirms it, and gives at most a hundred. A test can make it refuse, hang or cut the line.
/// </summary>
internal sealed class FakeTelegramServer : IAsyncDisposable
{
    /// <summary>A made-up token.</summary>
    public const string Token = "700000001:fixture-token_AAA";

    private readonly WebApplication _app;
    private readonly List<JsonElement> _updates = [];
    private readonly ConcurrentQueue<Func<HttpContext, Task>> _faults = new();
    private readonly ConcurrentQueue<JsonObject> _requests = new();

    private FakeTelegramServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost($"/bot{Token}/getUpdates", (RequestDelegate)AnswerAsync);
    }

    public string Url => _app.Urls.First();

    /// <summary>The bodies of the requests that reached the bot.</summary>
    public IReadOnlyList<JsonObject> Requests => [.. _requests];

    /// <summary>The numbers of the updates nobody has confirmed.</summary>
    public IReadOnlyList<long> Unconfirmed
    {
        get
        {
            lock (_updates)
            {
                return [.. _updates.Select(Id)];
            }
        }
    }

    public static async Task<FakeTelegramServer> StartAsync()
    {
        var server = new FakeTelegramServer();
        await server._app.StartAsync(TestContext.Current.CancellationToken);
        return server;
    }

    /// <summary>Adds plain posts of the channel with these numbers.</summary>
    public void Post(params IEnumerable<int> numbers)
    {
        lock (_updates)
        {
            _updates.AddRange(numbers.Select(n => JsonSerializer.SerializeToElement(new
            {
                update_id = 1000 + n,
                channel_post = new
                {
                    message_id = n,
                    date = 1767258000 + n,
                    chat = new { id = TelegramScenario.ChannelId, type = "channel", title = "Записки садовника" },
                    text = $"Секретный текст {n}",
                },
            })));
        }
    }

    /// <summary>The next request is answered with this instead.</summary>
    public void Fail(int status, string body) => _faults.Enqueue(async context =>
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsync(body);
    });

    /// <summary>The connection of the next request is cut.</summary>
    public void Cut() => _faults.Enqueue(context =>
    {
        context.Abort();
        return Task.CompletedTask;
    });

    /// <summary>The next request gets no answer.</summary>
    public void Hang() => _faults.Enqueue(async context =>
        await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing));

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private static long Id(JsonElement update) => update.GetProperty("update_id").GetInt64();

    private async Task AnswerAsync(HttpContext context)
    {
        var request = (await JsonSerializer.DeserializeAsync<JsonObject>(context.Request.Body))!;
        _requests.Enqueue(request);
        if (_faults.TryDequeue(out var fault))
        {
            await fault(context);
            return;
        }

        List<JsonElement> answer;
        lock (_updates)
        {
            if (request["offset"] is { } offset)
            {
                _updates.RemoveAll(u => Id(u) < offset.GetValue<long>());
            }

            answer = [.. _updates.Take(100)];
        }

        await context.Response.WriteAsJsonAsync(new { ok = true, result = answer });
    }
}
