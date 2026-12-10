using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Announcements;

namespace Platform.Telegram.Gateway;

/// <summary>
/// The loop of the gateway (ADR-0236): takes updates, hands their events to the broker one by one, and only then moves
/// the offset that lets Telegram forget them. Nothing is kept here: while the broker or Telegram is away, the updates wait
/// at Telegram, for 24 hours. What was delivered but not confirmed comes again and is recognised by its id.
/// One gateway per bot: of two that ask at once Telegram answers one with a conflict.
/// </summary>
internal sealed partial class UpdatePoller(
    IUpdateSource source, IEventSink sink, GatewayState state, OwnMessages own, TimeProvider time, ILogger<UpdatePoller> log)
    : BackgroundService
{
    public static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(1);

    private long? _offset;

    /// <summary>
    /// How long to wait after a failure: what Telegram told, never less, plus up to a second; otherwise twice as long after
    /// each failure in a row, up to <see cref="LongestPause"/>, less a random part of up to a half.
    /// </summary>
    /// <param name="failures">Failures in a row, from 1.</param>
    /// <param name="retryAfter">How long Telegram told to wait.</param>
    /// <param name="random">From 0 to 1.</param>
    public static TimeSpan Pause(int failures, TimeSpan? retryAfter, double random)
    {
        if (retryAfter is { } told)
        {
            return told + TimeSpan.FromSeconds(random);
        }

        var pause = FirstPause * Math.Pow(2, Math.Min(failures - 1, 10));
        return (pause < LongestPause ? pause : LongestPause) * (1 - (random / 2));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(log, source.Name);
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollAsync(stoppingToken);
                failures = 0;
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                // Stopping: what was not confirmed comes again after the next start.
            }
            catch (Exception error)
            {
                var telegram = error as TelegramUnavailableException;
                var reason = telegram?.Reason ?? GatewayState.DeliveryProblem;
                state.Failed(reason, telegram is not null);
                var pause = Pause(++failures, telegram?.RetryAfter, Random.Shared.NextDouble());
                if (reason is TelegramUnavailableException.Unauthorized or TelegramUnavailableException.Conflict)
                {
                    LogRefused(log, reason, pause);
                }
                else
                {
                    LogFailed(log, error, reason, pause);
                }

                await Task.Delay(pause, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        var asked = time.GetTimestamp();
        var updates = await source.ReceiveAsync(_offset, ct);
        state.Answered();
        if (updates.Count == 0)
        {
            // The offset has done its work. It is not kept: after a quiet week Telegram numbers the updates anew, and a
            // higher offset would throw the new ones away.
            _offset = null;

            // An empty answer comes after a long wait; one that comes at once must not turn this into a busy loop.
            var rest = FirstPause - time.GetElapsedTime(asked);
            if (rest > TimeSpan.Zero)
            {
                await Task.Delay(rest, time, ct);
            }

            return;
        }

        foreach (var update in updates.OrderBy(u => u.Id))
        {
            if (update.Event is { Message: TelegramMessageReceived { Chat.Kind: TelegramChatKind.Channel } message }
                && await own.IsOwnAsync(message.Chat.Id, message.MessageId, ct))
            {
                // The bot's own announcement (ADR-0257): never a new post of the channel.
                state.Skipped(UpdateOutcome.Ignored);
            }
            else if (update.Event is { } gatewayEvent)
            {
                await sink.DeliverAsync(gatewayEvent, ct);
                state.Delivered(gatewayEvent);
            }
            else
            {
                state.Skipped(update.Outcome);
                if (update.Outcome == UpdateOutcome.Malformed)
                {
                    LogMalformed(log, update.Id);
                }
            }

            _offset = update.Id + 1;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The Telegram gateway receives updates from {Source}")]
    private static partial void LogStarted(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The updates of Telegram were not passed on ({Reason}); they wait at Telegram, next attempt in {Pause}")]
    private static partial void LogFailed(ILogger logger, Exception error, string reason, TimeSpan pause);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Telegram refuses the bot ({Reason}): check the token, and that neither a webhook nor a second gateway uses it; next attempt in {Pause}")]
    private static partial void LogRefused(ILogger logger, string reason, TimeSpan pause);

    [LoggerMessage(Level = LogLevel.Error, Message = "The update {UpdateId} of Telegram could not be read and is skipped")]
    private static partial void LogMalformed(ILogger logger, long updateId);
}
