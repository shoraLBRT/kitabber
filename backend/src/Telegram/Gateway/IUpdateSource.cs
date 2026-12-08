namespace Platform.Telegram.Gateway;

/// <summary>An event for the core.</summary>
/// <param name="Id">
/// The message id on the bus. It is made of what happened, so a repeated update gives the same one and the inbox of a
/// consumer takes it once.
/// </param>
/// <param name="Message">A message of <c>Platform.Telegram.Contracts</c>.</param>
/// <param name="OccurredAt">When it happened by Telegram's clock.</param>
public sealed record GatewayEvent(Guid Id, object Message, DateTimeOffset OccurredAt);

/// <summary>What the gateway makes of an update.</summary>
internal enum UpdateOutcome
{
    /// <summary>It carries an event for the core.</summary>
    Event,

    /// <summary>Nothing the bridge needs: a private message, a service message, a bot's message.</summary>
    Ignored,

    /// <summary>It could not be read. Asked again, Telegram would give the same, so it is counted and left behind.</summary>
    Malformed,
}

/// <summary>An update of Telegram: its number, by which it is confirmed, and the event it carries, if any.</summary>
internal sealed record TelegramUpdate(long Id, UpdateOutcome Outcome, GatewayEvent? Event = null);

/// <summary>
/// Where the updates come from: the Bot API, the fake, or MTProto if the bot has to receive them that way (ADR-0003, В7).
/// </summary>
internal interface IUpdateSource
{
    string Name { get; }

    /// <summary>
    /// Waits for updates and returns them, or nothing after a while. <paramref name="offset"/> confirms every update
    /// before it: Telegram forgets them. Without it the first unconfirmed ones are returned.
    /// </summary>
    /// <exception cref="TelegramUnavailableException">Telegram did not answer or refused.</exception>
    Task<IReadOnlyList<TelegramUpdate>> ReceiveAsync(long? offset, CancellationToken ct);
}

/// <summary>Takes the events to the core.</summary>
internal interface IEventSink
{
    /// <summary>Returns when the broker has confirmed that it keeps the event.</summary>
    Task DeliverAsync(GatewayEvent gatewayEvent, CancellationToken ct);
}

/// <summary>Telegram did not give the updates.</summary>
/// <param name="reason">A short name for logs, metrics and the status: one of the constants.</param>
/// <param name="retryAfter">How long Telegram told to wait.</param>
internal sealed class TelegramUnavailableException(string reason, TimeSpan? retryAfter = null, Exception? inner = null)
    : Exception($"Telegram is not available: {reason}", inner)
{
    public const string RateLimited = "rate_limited";
    public const string Conflict = "conflict";
    public const string Unauthorized = "unauthorized";
    public const string Refused = "refused";
    public const string Network = "network";
    public const string Timeout = "timeout";
    public const string BadAnswer = "bad_answer";

    public string Reason { get; } = reason;

    public TimeSpan? RetryAfter { get; } = retryAfter;
}
