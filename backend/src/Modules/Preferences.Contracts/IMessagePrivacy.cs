namespace Platform.Modules.Preferences.Contracts;

/// <summary>Who may write to a person in private messages (E13-08, FR-MSG, ADR-0204).</summary>
public enum IncomingMessages
{
    /// <summary>Every account that may write at all; the default.</summary>
    Everyone = 1,

    /// <summary>Only the people the person follows: whose personal blog they are subscribed to («Подписки»).</summary>
    Subscriptions = 2,

    /// <summary>No one: the dialogs stay, nobody writes into them.</summary>
    Nobody = 3,
}

/// <summary>
/// The setting «Кто может писать мне» of the section «Сообщения» as the Messages module sees it (E13-08, ADR-0204): the
/// Preferences module answers over its own tables, so the sender's message is checked on the server.
/// </summary>
public interface IMessagePrivacy
{
    /// <summary>Who may write to <paramref name="accountId"/>; <see cref="IncomingMessages.Everyone"/> until changed.</summary>
    Task<IncomingMessages> IncomingMessagesAsync(Guid accountId, CancellationToken cancellationToken);
}
