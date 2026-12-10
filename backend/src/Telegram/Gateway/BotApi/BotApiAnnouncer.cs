using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Announcements;

namespace Platform.Telegram.Gateway.BotApi;

/// <summary>
/// The announcements through the Bot API (FR-TG-8, ADR-0257): <c>sendMessage</c> with the HTML markup of
/// <see cref="AnnouncementText"/> and a large preview of the post's link, which shows its picture. A bot that is not an
/// administrator of the channel, or may not post there, is refused for good; 429 carries <c>retry_after</c> (ADR-0003, Ф11).
/// </summary>
internal sealed class BotApiAnnouncer : ITelegramAnnouncer, IDisposable
{
    private static readonly TimeSpan _answerTimeout = TimeSpan.FromSeconds(30);

    private readonly Uri _sendMessage;
    private readonly HttpClient _http;

    public BotApiAnnouncer(BotApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _sendMessage = options.Method("sendMessage");
        _http = new HttpClient(new SocketsHttpHandler
        {
            // No trace of these requests: the address holds the token.
            ActivityHeadersPropagator = null,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    public void Dispose() => _http.Dispose();

    public async Task<int> SendAsync(SendTelegramAnnouncement command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_answerTimeout);
        HttpStatusCode status;
        string body;
        try
        {
            using var request = JsonContent.Create(
                new SendMessage(
                    command.ChannelId,
                    AnnouncementText.Html(command),
                    "HTML",
                    new LinkPreviewOptions(command.Url.AbsoluteUri, PreferLargeMedia: true)),
                options: BotApiJson.Options);
            using var response = await _http.PostAsync(_sendMessage, request, timeout.Token);
            status = response.StatusCode;
            body = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.Timeout);
        }
        catch (HttpRequestException error)
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.Network, inner: error);
        }

        Answer? answer;
        try
        {
            answer = JsonSerializer.Deserialize<Answer>(body, BotApiJson.Options);
        }
        catch (JsonException)
        {
            answer = null;
        }

        if (answer is { Ok: true, Result.MessageId: > 0 })
        {
            return answer.Result.MessageId;
        }

        throw status switch
        {
            // "Bad Request: chat not found", or "need administrator rights in the channel chat".
            HttpStatusCode.BadRequest when IsNoAccess(answer?.Description) =>
                new TelegramAnnouncementRefusedException(TelegramAnnouncementFailure.NoAccess),
            HttpStatusCode.BadRequest => new TelegramAnnouncementRefusedException(TelegramAnnouncementFailure.Rejected),
            // "Forbidden: bot is not a member of the channel chat".
            HttpStatusCode.Forbidden => new TelegramAnnouncementRefusedException(TelegramAnnouncementFailure.NoAccess),
            HttpStatusCode.TooManyRequests => new TelegramUnavailableException(
                TelegramUnavailableException.RateLimited,
                answer?.Parameters?.RetryAfter is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : null),
            HttpStatusCode.Unauthorized or HttpStatusCode.NotFound => new TelegramUnavailableException(TelegramUnavailableException.Unauthorized),
            HttpStatusCode.OK => new TelegramUnavailableException(TelegramUnavailableException.BadAnswer),
            _ => new TelegramUnavailableException(TelegramUnavailableException.Refused),
        };
    }

    private static bool IsNoAccess(string? description) =>
        description is not null
        && (description.Contains("chat not found", StringComparison.OrdinalIgnoreCase)
            || description.Contains("rights", StringComparison.OrdinalIgnoreCase)
            || description.Contains("not a member", StringComparison.OrdinalIgnoreCase));

    private sealed record SendMessage(long ChatId, string Text, string ParseMode, LinkPreviewOptions LinkPreviewOptions);

    private sealed record LinkPreviewOptions(string Url, bool PreferLargeMedia);

    private sealed record Answer(bool Ok, SentMessage? Result, string? Description, AnswerParameters? Parameters);

    private sealed record SentMessage(int MessageId);

    private sealed record AnswerParameters(int? RetryAfter);
}
