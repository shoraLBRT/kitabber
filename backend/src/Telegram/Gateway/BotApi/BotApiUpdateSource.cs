using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Platform.Telegram.Gateway.BotApi;

/// <summary>The address and the bot. Not a record: its text would show the token.</summary>
internal sealed class BotApiOptions(Uri url, string token)
{
    /// <summary>The method's address. The token is in it, so it must not get into a log or a trace.</summary>
    public Uri Method(string name) => new(url, $"{url.AbsolutePath.TrimEnd('/')}/bot{token}/{name}");

    /// <summary>The address of a file by the path <c>getFile</c> gave. The token is in it too.</summary>
    public Uri File(string path) => new(url, $"{url.AbsolutePath.TrimEnd('/')}/file/bot{token}/{path.TrimStart('/')}");
}

/// <summary>
/// The updates of the bridge's bot by long polling (<c>getUpdates</c>, ADR-0003): the gateway opens every connection
/// itself. The client is made here and not by <c>IHttpClientFactory</c>, which logs the address of every request.
/// </summary>
internal sealed class BotApiUpdateSource : IUpdateSource, IDisposable
{
    /// <summary>How long Telegram holds a request while there is nothing to tell.</summary>
    public static readonly TimeSpan LongPoll = TimeSpan.FromSeconds(30);

    /// <summary>How long the whole answer may take.</summary>
    public static readonly TimeSpan Timeout = LongPoll + TimeSpan.FromSeconds(15);

    /// <summary>Updates in one answer, the most Telegram gives; also all the gateway ever holds.</summary>
    public const int BatchSize = 100;

    private const int _maxAnswerBytes = 32 * 1024 * 1024;

    // Only what the bridge reads: the rest Telegram does not send (reactions, for one, ADR-0003, Ф9).
    private static readonly string[] _kinds =
        ["message", "edited_message", "channel_post", "edited_channel_post", "my_chat_member"];

    private readonly Uri _getUpdates;
    private readonly TimeProvider _time;
    private readonly HttpClient _http;

    public BotApiUpdateSource(BotApiOptions options, TimeProvider time)
    {
        _getUpdates = options.Method("getUpdates");
        _time = time;
        _http = new HttpClient(new SocketsHttpHandler
        {
            // No trace of these requests: a span would hold the address with the token.
            ActivityHeadersPropagator = null,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            MaxResponseContentBufferSize = _maxAnswerBytes,
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    public string Name => nameof(GatewayProvider.BotApi);

    public void Dispose() => _http.Dispose();

    public async Task<IReadOnlyList<TelegramUpdate>> ReceiveAsync(long? offset, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(Timeout, _time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var request = JsonContent.Create(
                new GetUpdates(offset, BatchSize, (int)LongPoll.TotalSeconds, _kinds), options: BotApiJson.Options);
            using var response = await _http.PostAsync(_getUpdates, request, both.Token);
            var body = await response.Content.ReadAsStringAsync(both.Token);
            return Read(response.StatusCode, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.Timeout);
        }
        catch (HttpRequestException error)
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.Network, inner: error);
        }
    }

    private IReadOnlyList<TelegramUpdate> Read(HttpStatusCode status, string body)
    {
        Answer? answer;
        try
        {
            answer = JsonSerializer.Deserialize<Answer>(body, BotApiJson.Options);
        }
        catch (JsonException)
        {
            // The text of the error may quote a message, so it is not passed on.
            answer = null;
        }

        if (answer is { Ok: true, Result: { } updates })
        {
            var now = _time.GetUtcNow();
            return [.. updates.Select(update => BotApiUpdateReader.Read(update, now))];
        }

        TimeSpan? retryAfter = answer?.Parameters?.RetryAfter is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : null;
        throw new TelegramUnavailableException(
            status switch
            {
                HttpStatusCode.TooManyRequests => TelegramUnavailableException.RateLimited,
                HttpStatusCode.Conflict => TelegramUnavailableException.Conflict,
                // Telegram answers 404 to a token it does not know.
                HttpStatusCode.Unauthorized or HttpStatusCode.NotFound => TelegramUnavailableException.Unauthorized,
                HttpStatusCode.OK => TelegramUnavailableException.BadAnswer,
                _ => TelegramUnavailableException.Refused,
            },
            retryAfter);
    }

    private sealed record GetUpdates(long? Offset, int Limit, int Timeout, IReadOnlyList<string> AllowedUpdates);

    private sealed record Answer(bool Ok, IReadOnlyList<JsonElement>? Result, AnswerParameters? Parameters);

    private sealed record AnswerParameters(int? RetryAfter);
}

internal static class BotApiJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
