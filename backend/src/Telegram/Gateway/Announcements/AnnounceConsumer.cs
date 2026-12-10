using MassTransit;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Announcements;

/// <summary>
/// Does <see cref="ITelegramGateway.AnnounceAsync"/> (FR-TG-8, ADR-0257) and answers through the events' queue. While
/// Telegram asks to wait (ADR-0003, Ф11: 429 and <c>retry_after</c>) the command waits as long as it was told and is tried
/// again; any other failure to answer goes back to the queue's retries. The number of the bot's message is remembered
/// before the answer, so the poller never passes the announcement on as a new post.
/// </summary>
internal sealed class AnnounceConsumer(ITelegramAnnouncer announcer, OwnMessages own, IEventSink sink, TimeProvider time)
    : IConsumer<SendTelegramAnnouncement>
{
    /// <summary>How many times in a row Telegram may ask to wait before the command goes back to the queue.</summary>
    public const int RateLimitedTries = 5;

    /// <summary>The longest wait Telegram's answer is taken at its word for.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    public Task Consume(ConsumeContext<SendTelegramAnnouncement> context) =>
        AnswerAsync(context.Message, context.CancellationToken);

    /// <summary>Publishes the announcement and delivers the answer.</summary>
    public async Task AnswerAsync(SendTelegramAnnouncement command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        object answer;
        for (var tries = 1; ; tries++)
        {
            try
            {
                using (own.Sending(command.ChannelId))
                {
                    var message = await announcer.SendAsync(command, ct);
                    own.Sent(command.ChannelId, message);
                    answer = new TelegramAnnouncementSent(command.RequestId, command.ChannelId, message);
                }

                break;
            }
            catch (TelegramAnnouncementRefusedException refused)
            {
                answer = new TelegramAnnouncementNotSent(command.RequestId, command.ChannelId, refused.Failure);
                break;
            }
            catch (TelegramUnavailableException limited)
                when (limited.Reason == TelegramUnavailableException.RateLimited && tries < RateLimitedTries)
            {
                var wait = limited.RetryAfter is { } told && told < LongestWait ? told : TimeSpan.FromSeconds(tries);
                await Task.Delay(wait, time, ct);
            }
        }

        await sink.DeliverAsync(new GatewayEvent(Guid.NewGuid(), answer, time.GetUtcNow()), ct);
    }
}
