using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Announcements;

/// <summary>Where the gateway publishes the announcements of the platform's posts (FR-TG-8, ADR-0257): the Bot API, or the fake.</summary>
internal interface ITelegramAnnouncer
{
    /// <summary>
    /// Publishes the announcement and returns the number of its message in the channel. Throws
    /// <see cref="TelegramAnnouncementRefusedException"/> when Telegram will not take it, and
    /// <see cref="TelegramUnavailableException"/> when it cannot answer now or asks to wait.
    /// </summary>
    Task<int> SendAsync(SendTelegramAnnouncement command, CancellationToken ct);
}

/// <summary>Telegram will not publish the announcement, and asking again will not help.</summary>
internal sealed class TelegramAnnouncementRefusedException(TelegramAnnouncementFailure failure)
    : Exception($"Telegram does not publish the announcement: {failure}")
{
    public TelegramAnnouncementFailure Failure { get; } = failure;
}
