using Microsoft.Extensions.Logging;
using Platform.Realtime;

namespace Platform.Modules.Messages;

/// <summary>
/// The realtime events of the dialogs (E13-03, ADR-0203), each in the topic <c>account:&lt;id&gt;</c> of the person it
/// is for, so every open page of that person gets it:
/// <list type="bullet">
/// <item><c>messages.sent</c> — a new message (<see cref="MessageView"/>), to both participants: the peer sees it
/// without reloading, the sender's other tabs see it too;</item>
/// <item><c>dialogs.read</c> — the account read a dialog (<see cref="DialogReadEvent"/>), to that account only: its
/// other tabs update the unread counter.</item>
/// </list>
/// They are sent after the change is committed; a channel that cannot take them undoes nothing — the pages read the
/// dialog again when they reconnect.
/// </summary>
public static partial class MessageEvents
{
    public const string SentType = "messages.sent";
    public const string ReadType = "dialogs.read";

    internal static async Task PublishSentAsync(
        IRealtimePublisher publisher, ILogger logger, Dialog dialog, MessageView message, CancellationToken ct)
    {
        foreach (var account in new[] { dialog.FirstAccountId, dialog.SecondAccountId })
        {
            await PublishAsync(publisher, logger, account, SentType, message, ct);
        }
    }

    internal static Task PublishReadAsync(
        IRealtimePublisher publisher, ILogger logger, Guid account, DialogReadEvent read, CancellationToken ct) =>
        PublishAsync(publisher, logger, account, ReadType, read, ct);

    private static async Task PublishAsync(
        IRealtimePublisher publisher, ILogger logger, Guid account, string type, object data, CancellationToken ct)
    {
        try
        {
            await publisher.PublishAsync(RealtimeTopic.Account(account), type, data, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            NotPublished(logger, e, type, account);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The event {Type} was not sent to the pages of {AccountId}")]
    private static partial void NotPublished(ILogger logger, Exception exception, string type, Guid accountId);
}

/// <summary>The data of <c>dialogs.read</c>: the dialog read and the account's unread messages after it.</summary>
/// <param name="DialogId">The dialog marked read.</param>
/// <param name="Unread">The unread messages of all the account's dialogs.</param>
/// <param name="Dialogs">The dialogs that have unread messages.</param>
public sealed record DialogReadEvent(Guid DialogId, int Unread, int Dialogs);
