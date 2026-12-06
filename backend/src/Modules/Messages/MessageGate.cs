using Microsoft.AspNetCore.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Messages;

/// <summary>Why a message may not go to its recipient (E13-08, ADR-0204).</summary>
public enum MessageRefusal
{
    /// <summary>The recipient put the sender on their black list (E11-06, ADR-0091).</summary>
    Blocked = 1,

    /// <summary>The recipient takes messages from no one.</summary>
    Closed = 2,

    /// <summary>The recipient takes messages only from the people they follow, and does not follow the sender.</summary>
    SubscriptionsOnly = 3,
}

/// <summary>
/// Whether the recipient lets the sender write (E13-08, FR-MSG, ADR-0204): their black list first, then their setting
/// «Кто может писать мне». Asked before every new message, so a dialog made earlier closes too; reading it stays.
/// </summary>
public sealed class MessageGate(
    IBlockList blocks, IMessagePrivacy privacy, IBlogDirectory blogs, IBlogSubscriptions subscriptions)
{
    /// <summary>The problem code of a recipient who blocked the sender.</summary>
    public const string RecipientBlockedCode = "messages.recipient_blocked";

    /// <summary>The problem code of a recipient who takes messages from no one.</summary>
    public const string RecipientClosedCode = "messages.recipient_closed";

    /// <summary>The problem code of a recipient who takes messages only from the people they follow.</summary>
    public const string RecipientSubscriptionsOnlyCode = "messages.recipient_subscriptions_only";

    /// <summary>The rule without a database: <c>null</c> when the message may go.</summary>
    public static MessageRefusal? Decide(bool blocked, IncomingMessages incoming, bool recipientFollowsSender) =>
        blocked ? MessageRefusal.Blocked
        : incoming switch
        {
            IncomingMessages.Nobody => MessageRefusal.Closed,
            IncomingMessages.Subscriptions when !recipientFollowsSender => MessageRefusal.SubscriptionsOnly,
            _ => null,
        };

    /// <summary>Why <paramref name="sender"/> may not write to <paramref name="recipient"/>, or <c>null</c>.</summary>
    public async Task<MessageRefusal?> RefusalAsync(Guid sender, Guid recipient, CancellationToken ct)
    {
        if (await blocks.IsBlockedAsync(recipient, sender, ct))
        {
            return MessageRefusal.Blocked;
        }

        var incoming = await privacy.IncomingMessagesAsync(recipient, ct);
        var follows = incoming == IncomingMessages.Subscriptions && await FollowsAsync(recipient, sender, ct);
        return Decide(false, incoming, follows);
    }

    /// <summary>The <c>403</c> of a refusal.</summary>
    public static IResult Problem(MessageRefusal refusal) => refusal switch
    {
        MessageRefusal.Blocked => ApiProblems.Forbidden(
            RecipientBlockedCode, "The recipient blocked the sender."),
        MessageRefusal.Closed => ApiProblems.Forbidden(
            RecipientClosedCode, "The recipient takes no messages."),
        _ => ApiProblems.Forbidden(
            RecipientSubscriptionsOnlyCode, "The recipient takes messages only from the people they follow."),
    };

    // «Подписки»: the recipient is subscribed to the sender's personal blog (ADR-0085). No blog, no subscription.
    private async Task<bool> FollowsAsync(Guid recipient, Guid sender, CancellationToken ct)
    {
        var cards = await blogs.CardsAsync([], [sender], ct);
        return cards.FirstOrDefault(c => c.Kind == BlogKind.Personal && c.OwnerAccountId == sender) is { } blog
            && await subscriptions.IsSubscribedAsync(recipient, blog.Id, ct);
    }
}
