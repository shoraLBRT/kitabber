using MassTransit;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Limits;

namespace Platform.Telegram.Gateway.Announcements;

/// <summary>
/// Does <see cref="ITelegramGateway.AnnounceAsync"/> (FR-TG-8, ADR-0257) and answers through the events' queue. Every send
/// takes its turn from <see cref="SendLimiter"/> (ADR-0003, Ф11; ADR-0258). While Telegram asks to wait (429 and
/// <c>retry_after</c>) the channel is held as long as it was told, at most <see cref="LongestWait"/> at a time, and the
/// announcement is sent again: it waits for as long as Telegram asks and is never dropped for the limits. Any other failure
/// to answer goes back to the queue's retries. The number of the bot's message is remembered before the answer, so the
/// poller never passes the announcement on as a new post.
/// </summary>
internal sealed class AnnounceConsumer(
    ITelegramAnnouncer announcer, OwnMessages own, SendLimiter limiter, IEventSink sink, TimeProvider time)
    : IConsumer<SendTelegramAnnouncement>
{
    /// <summary>The longest wait Telegram's answer is taken at its word for at a time.</summary>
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
            await limiter.WaitAsync(command.ChannelId, ct);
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
            catch (TelegramUnavailableException limited) when (limited.Reason == TelegramUnavailableException.RateLimited)
            {
                limiter.Hold(command.ChannelId, Wait(limited.RetryAfter, tries));
            }
        }

        await sink.DeliverAsync(new GatewayEvent(Guid.NewGuid(), answer, time.GetUtcNow()), ct);
    }

    /// <summary>Telegram's wait, at most <see cref="LongestWait"/>; without one, a pause that doubles from a second.</summary>
    internal static TimeSpan Wait(TimeSpan? told, int tries) =>
        told is { } wait && wait > TimeSpan.Zero
            ? (wait < LongestWait ? wait : LongestWait)
            : TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Min(tries - 1, 16)), LongestWait.TotalSeconds));
}
