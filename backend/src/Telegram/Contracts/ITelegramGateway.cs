namespace Platform.Telegram.Contracts;

/// <summary>
/// The Telegram gateway as the core sees it (ADR-0003, ADR-0236): commands go to it through the queue and wait there
/// while it is away, the answers and everything that happens in the channels come back as events (<see
/// cref="TelegramMessageReceived"/>, <see cref="TelegramAccessChanged"/>, …), never as a return value. A task that needs
/// something new from Telegram adds a method here, a command and an event beside it.
/// </summary>
public interface ITelegramGateway
{
    /// <summary>
    /// Asks the gateway how it is; it answers with <see cref="TelegramGatewayStatusReported"/> of the same
    /// <paramref name="requestId"/>. No answer means that the gateway does not run or has no way to the broker.
    /// </summary>
    Task RequestStatusAsync(Guid requestId, CancellationToken ct = default);
}
