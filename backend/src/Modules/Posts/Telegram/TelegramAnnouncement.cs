using MassTransit;

namespace Platform.Modules.Posts.Telegram;

/// <summary>Where an announcement of a post in a channel is (FR-TG-8, ADR-0257).</summary>
public enum TelegramAnnouncementStatus
{
    /// <summary>Asked for: on its way to the gateway or waiting for Telegram.</summary>
    Sending,

    /// <summary>In the channel.</summary>
    Sent,

    /// <summary>Not published; the author may ask again.</summary>
    Failed,
}

/// <summary>Why an announcement was not published (ADR-0257).</summary>
public enum TelegramAnnouncementFailureReason
{
    /// <summary>The bot is not in the channel or may not post there.</summary>
    NoAccess,

    /// <summary>Telegram refused the message.</summary>
    Rejected,

    /// <summary>The channel was unlinked or its announcements turned off before the announcement left.</summary>
    Off,

    /// <summary>The post is no longer public, or the announcements are not set up on this platform.</summary>
    Unavailable,
}

/// <summary>
/// An announcement of a platform's post in a linked channel (FR-TG-8, E19-19, ADR-0257): one per post and channel, so a
/// post is announced in a channel once; a failed one is asked again in the same row. Its <see cref="Id"/> is the request
/// the gateway answers, and <see cref="MessageId"/> the bot's message, which the relay never carries back.
/// </summary>
public sealed class TelegramAnnouncement
{
    public Guid Id { get; init; }

    public Guid PostId { get; init; }

    /// <summary>The channel, as the gateway names it.</summary>
    public string Channel { get; init; } = string.Empty;

    /// <summary>The author who asked.</summary>
    public Guid AccountId { get; init; }

    public TelegramAnnouncementStatus Status { get; private set; }

    public TelegramAnnouncementFailureReason? Failure { get; private set; }

    /// <summary>The bot's message in the channel, once sent.</summary>
    public int? MessageId { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>A new announcement of <paramref name="postId"/> in <paramref name="channel"/>.</summary>
    public static TelegramAnnouncement Request(Guid postId, string channel, Guid accountId, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        return new TelegramAnnouncement
        {
            Id = Guid.CreateVersion7(now),
            PostId = postId,
            Channel = channel,
            AccountId = accountId,
            Status = TelegramAnnouncementStatus.Sending,
            RequestedAt = now,
        };
    }

    /// <summary>A failed announcement is asked again; <c>false</c> when it is sent or on its way already.</summary>
    public bool Retry(DateTimeOffset now)
    {
        if (Status != TelegramAnnouncementStatus.Failed)
        {
            return false;
        }

        Status = TelegramAnnouncementStatus.Sending;
        Failure = null;
        RequestedAt = now;
        return true;
    }

    /// <summary>The gateway published it as <paramref name="messageId"/>; <c>false</c> when it is not on its way.</summary>
    public bool Sent(int messageId, DateTimeOffset now)
    {
        if (Status != TelegramAnnouncementStatus.Sending)
        {
            return false;
        }

        Status = TelegramAnnouncementStatus.Sent;
        MessageId = messageId;
        SentAt = now;
        return true;
    }

    /// <summary>It was not published; <c>false</c> when it is not on its way.</summary>
    public bool Fail(TelegramAnnouncementFailureReason reason)
    {
        if (Status != TelegramAnnouncementStatus.Sending)
        {
            return false;
        }

        Status = TelegramAnnouncementStatus.Failed;
        Failure = reason;
        return true;
    }
}

/// <summary>
/// An announcement was asked for (ADR-0257): an internal message of the Posts module, from the API through its outbox to
/// the workers, which hand it to the gateway.
/// </summary>
[MessageUrn(Name)]
[EntityName(Name)]
public sealed record TelegramAnnouncementRequested(Guid AnnouncementId)
{
    public const string Name = "posts.telegram.announcement-requested.v1";
}
