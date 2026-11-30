namespace Platform.Modules.Moderation.Contracts;

/// <summary>
/// The sanctions a moderator puts on a post (FR-MOD, E15-04, ADR-0169). Every one but <see cref="Purge"/> is lifted
/// again («Отменить»); the names are those of the API and the journal and are never renamed.
/// </summary>
public static class SanctionKinds
{
    /// <summary>The post leaves every feed and stays reachable by its link.</summary>
    public const string FeedExclusion = "feed_exclusion";

    /// <summary>The post leaves its topic for the author's personal blog and is not moved back by the author.</summary>
    public const string TopicRemoval = "topic_removal";

    /// <summary>The post is taken off: the author's draft again, which the author cannot publish until it is lifted.</summary>
    public const string Unpublishing = "unpublishing";

    /// <summary>The post is deleted softly: no one sees it until it is lifted.</summary>
    public const string Deletion = "deletion";

    /// <summary>The post is erased for good: its text goes and nothing brings it back (an admin's right).</summary>
    public const string Purge = "purge";

    /// <summary>The sanctions that are lifted again, in the order of the admin panel.</summary>
    public static IReadOnlyList<string> Reversible { get; } = [FeedExclusion, TopicRemoval, Unpublishing, Deletion];
}

/// <summary>A reason of a sanction: its code in the API and the journal, and its name for the author.</summary>
/// <param name="Code">The code, such as <c>spam</c>.</param>
/// <param name="Title">The name in Russian, shown to the author in the notification.</param>
public sealed record SanctionReason(string Code, string Title);

/// <summary>
/// The reasons of a sanction (ADR-0169): the categories of docs/content-policy.md. The reference list the owner edits
/// without a programmer comes with the rules of the community (E15-17, #158); until then this fixed set is the list,
/// and its codes are the keys that list keeps.
/// </summary>
public static class SanctionReasons
{
    /// <summary>The reason that needs the moderator's note to say what it is.</summary>
    public const string Other = "other";

    public static IReadOnlyList<SanctionReason> All { get; } =
    [
        new("explicit", "Пошлость и откровенный контент"),
        new("abuse", "Оскорбления и травля"),
        new("illegal", "Запрещённое законом"),
        new("spam", "Спам и обман"),
        new("forbidden_promotion", "Пропаганда запретного"),
        new(Other, "Другое"),
    ];

    /// <summary>The reason of <paramref name="code"/>; <c>null</c> for an unknown code.</summary>
    public static SanctionReason? Find(string? code) => All.FirstOrDefault(r => r.Code == code);
}

/// <summary>
/// A moderator put a sanction on a post (E15-04, ADR-0169): an internal event, published through the outbox of the
/// Moderation module with the sanction and its journal line. It carries what the author is told, so the Notifications
/// module notifies them without asking anyone; the moderator is not in it — the author hears from «Модерация».
/// </summary>
/// <param name="SanctionId">The sanction; for a purge, a new id of the action.</param>
/// <param name="PostId">The post.</param>
/// <param name="AuthorAccountId">The post's author, who is notified.</param>
/// <param name="Kind">One of <see cref="SanctionKinds"/>.</param>
/// <param name="Reason">The name of the reason (<see cref="SanctionReason.Title"/>).</param>
/// <param name="Note">The moderator's words to the author; <c>null</c> without any.</param>
/// <param name="OccurredAt">When the sanction was put.</param>
public sealed record PostSanctioned(
    Guid SanctionId,
    Guid PostId,
    Guid AuthorAccountId,
    string Kind,
    string Reason,
    string? Note,
    DateTimeOffset OccurredAt);

/// <summary>A moderator lifted a sanction of a post (E15-04, ADR-0169); the author is told.</summary>
/// <param name="SanctionId">The sanction lifted.</param>
/// <param name="PostId">The post.</param>
/// <param name="AuthorAccountId">The post's author, who is notified.</param>
/// <param name="Kind">One of <see cref="SanctionKinds.Reversible"/>.</param>
/// <param name="OccurredAt">When it was lifted.</param>
public sealed record PostSanctionLifted(
    Guid SanctionId,
    Guid PostId,
    Guid AuthorAccountId,
    string Kind,
    DateTimeOffset OccurredAt);
