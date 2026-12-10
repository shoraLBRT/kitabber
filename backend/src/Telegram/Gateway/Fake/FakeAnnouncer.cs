using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Announcements;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// The announcements of the fake (FR-TG-8, ADR-0257): the fake channel (<see cref="TelegramScenario.ChannelId"/>) takes
/// them and numbers them from <see cref="FirstMessageId"/>; the bot may not post in any other channel.
/// </summary>
internal sealed class FakeAnnouncer : ITelegramAnnouncer
{
    /// <summary>The number of the first announcement: above every message of the recordings.</summary>
    public const int FirstMessageId = 100_000;

    private int _next = FirstMessageId - 1;

    public Task<int> SendAsync(SendTelegramAnnouncement command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        _ = AnnouncementText.Html(command);
        return command.ChannelId == TelegramScenario.ChannelId
            ? Task.FromResult(Interlocked.Increment(ref _next))
            : throw new TelegramAnnouncementRefusedException(TelegramAnnouncementFailure.NoAccess);
    }
}
