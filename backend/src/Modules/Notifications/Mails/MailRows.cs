namespace Platform.Modules.Notifications.Mails;

/// <summary>
/// A notification waiting for a mail (E12-07, ADR-0213), written with it when its recipient takes its type by mail. The
/// row goes when the letter is written or when there is nothing to send any more, and with its notification.
/// </summary>
public sealed class WaitingMail
{
    public Guid NotificationId { get; init; }

    /// <summary>The recipient of the notification.</summary>
    public Guid AccountId { get; init; }

    /// <summary>When it began to wait: the moment it was written, not the moment of the action.</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>When the last letters to an account were written (E12-07, ADR-0213); no row before the first.</summary>
public sealed class MailState
{
    public Guid AccountId { get; init; }

    /// <summary>The last instant mail: the next one waits for <see cref="NotificationMailRules.Gap"/>.</summary>
    public DateTimeOffset? LastInstantAt { get; set; }

    /// <summary>The last digest dealt with, by its moment in the schedule, sent or not: none is sent twice.</summary>
    public DateTimeOffset? LastDigestAt { get; set; }
}
