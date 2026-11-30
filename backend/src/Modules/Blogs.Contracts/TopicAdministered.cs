namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// The actions of the administration on a topic (E15-12, ADR-0176). The names are those of the event and of the
/// moderators' journal and are never renamed.
/// </summary>
public static class TopicAdminActions
{
    /// <summary>The topic is hidden from the catalogue, the search and the feeds.</summary>
    public const string Hide = "topic_hide";

    /// <summary>The topic is shown again.</summary>
    public const string Show = "topic_show";

    /// <summary>The topic got a new name or address; the old address leads to the new one.</summary>
    public const string Rename = "topic_rename";

    /// <summary>The topic was merged into another: its posts and subscribers moved there. It cannot be undone.</summary>
    public const string Merge = "topic_merge";

    /// <summary>The topic got a new owner without the consent of ADR-0121.</summary>
    public const string ChangeOwner = "topic_owner";

    public static IReadOnlyList<string> All { get; } = [Hide, Show, Rename, Merge, ChangeOwner];
}

/// <summary>
/// An administrator acted on a topic (E15-12, ADR-0176): an internal event of the platform, published through the outbox
/// of the Blogs module in the same transaction as the change. The Moderation module writes it into the moderators'
/// journal; for <see cref="TopicAdminActions.Merge"/> the Posts module moves the posts of <see cref="TopicId"/> into
/// <see cref="IntoTopicId"/>, and the Notifications module tells the owner of a merged topic and both owners of a topic
/// that changed hands.
/// </summary>
/// <param name="TopicId">The topic acted on; for a merge, the topic that is gone.</param>
/// <param name="Action">One of <see cref="TopicAdminActions"/>.</param>
/// <param name="ActorAccountId">The administrator.</param>
/// <param name="OwnerAccountId">The topic's owner after the action; <c>null</c> for a topic without one.</param>
/// <param name="FormerOwnerAccountId">For <see cref="TopicAdminActions.ChangeOwner"/>, the owner before; else <c>null</c>.</param>
/// <param name="IntoTopicId">For <see cref="TopicAdminActions.Merge"/>, the topic that took the posts; else <c>null</c>.</param>
/// <param name="Note">What changed, for the journal, such as the old and the new name; <c>null</c> when nothing is to say.</param>
/// <param name="OccurredAt">When it happened.</param>
public sealed record TopicAdministered(
    Guid TopicId,
    string Action,
    Guid ActorAccountId,
    Guid? OwnerAccountId,
    Guid? FormerOwnerAccountId,
    Guid? IntoTopicId,
    string? Note,
    DateTimeOffset OccurredAt);
