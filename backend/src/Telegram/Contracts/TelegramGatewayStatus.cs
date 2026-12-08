using MassTransit;

namespace Platform.Telegram.Contracts;

/// <summary>The command of <see cref="ITelegramGateway.RequestStatusAsync"/>.</summary>
[MessageUrn(TelegramMessageNames.ReportStatus)]
[EntityName(TelegramMessageNames.ReportStatus)]
public sealed record ReportTelegramGatewayStatus(Guid RequestId);

/// <summary>How the gateway is: the core's only view of it, as the gateway has no open port.</summary>
/// <param name="RequestId">The request it answers.</param>
/// <param name="At">The time of the answer by the gateway's clock.</param>
/// <param name="Source">Where the events come from: <c>BotApi</c> or <c>Fake</c>.</param>
/// <param name="Connected">Whether Telegram answered the last question.</param>
/// <param name="LastAnswerAt">When Telegram last answered, with events or without; <c>null</c> if never since the start.</param>
/// <param name="LastDeliveryAt">When the broker last took an event of Telegram.</param>
/// <param name="Lag">How long that event was on its way: from Telegram's time of it to the delivery.</param>
/// <param name="Problem">Why the last attempt failed, such as <c>rate_limited</c>; <c>null</c> when it did not.</param>
[MessageUrn(TelegramMessageNames.StatusReported)]
[EntityName(TelegramMessageNames.StatusReported)]
public sealed record TelegramGatewayStatusReported(
    Guid RequestId,
    DateTimeOffset At,
    string Source,
    bool Connected,
    DateTimeOffset? LastAnswerAt,
    DateTimeOffset? LastDeliveryAt,
    TimeSpan? Lag,
    string? Problem);
