namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// The author unlinked a Telegram channel from their blog (FR-TG-1, E19-18, ADR-0256): an internal event of the platform,
/// published through the outbox of the Blogs module in the same transaction as the unlinking. The Comments module erases
/// the guest comments of the channel's posts whatever the author chose; the Posts module takes the posts carried over
/// from the channel off when the author chose to hide them.
/// </summary>
/// <param name="BlogId">The blog the channel was linked to.</param>
/// <param name="OwnerAccountId">The blog's owner, who unlinked it: the author of the carried-over posts.</param>
/// <param name="Channel">The channel, as the gateway names it.</param>
/// <param name="HidePosts">The posts carried over from the channel are taken off: they become the author's drafts.</param>
/// <param name="OccurredAt">When the channel was unlinked.</param>
public sealed record ChannelUnlinked(
    Guid BlogId,
    Guid OwnerAccountId,
    string Channel,
    bool HidePosts,
    DateTimeOffset OccurredAt);
