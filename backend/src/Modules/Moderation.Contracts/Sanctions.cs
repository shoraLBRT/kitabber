namespace Platform.Modules.Moderation.Contracts;

/// <summary>
/// The sanctions a moderator puts on a post (FR-MOD, E15-04, ADR-0169) or a comment (E15-04b, ADR-0225). Every one but <see cref="Purge"/> is lifted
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

    /// <summary>
    /// The post is blocked on a request of an authority or a court (E15-07, ADR-0191): for everyone, its author too, it
    /// answers 451 with a placeholder that names who asked, and it leaves the feeds and the search. It is put and lifted
    /// at its own address with the ground (who asked, the document), not among <see cref="Reversible"/>.
    /// </summary>
    public const string LegalBlock = "legal_block";

    /// <summary>
    /// A comment is deleted (E15-04b, ADR-0225): with replies it stays as their stub, without them nothing is seen; its
    /// text and attachments are kept until it is lifted.
    /// </summary>
    public const string CommentDeletion = "comment_deletion";

    /// <summary>A comment is hidden with every reply under it (E15-04b, ADR-0225); lifting it shows the thread again.</summary>
    public const string CommentThreadHiding = "comment_thread_hiding";

    /// <summary>The sanctions of a comment, each lifted again (ADR-0225).</summary>
    public static IReadOnlyList<string> OfComments { get; } = [CommentDeletion, CommentThreadHiding];

    /// <summary>The sanctions of a post that are lifted again, in the order of the admin panel.</summary>
    public static IReadOnlyList<string> Reversible { get; } = [FeedExclusion, TopicRemoval, Unpublishing, Deletion];
}

/// <summary>
/// A reason of a sanction: its code in the API and the journal, its name for the author and the point of the rules it
/// stands on (E15-16, ADR-0190).
/// </summary>
/// <param name="Code">The code, such as <c>spam</c>.</param>
/// <param name="Title">The name in Russian, shown to the author in the notification.</param>
/// <param name="Rule">
/// The point of the rules, shown to the author with the reason: the number of the category in «Что запрещено» of
/// docs/content-policy.md until the rules of the community (E15-17, #158) number their own; <c>null</c> for
/// <see cref="SanctionReasons.Other"/>, which stands on no one point.
/// </param>
public sealed record SanctionReason(string Code, string Title, string? Rule = null);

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
        new("explicit", "Пошлость и откровенный контент", "1"),
        new("abuse", "Оскорбления и травля", "2"),
        new("illegal", "Запрещённое законом", "3"),
        new("spam", "Спам и обман", "4"),
        new("forbidden_promotion", "Пропаганда запретного", "5"),
        new(Other, "Другое"),
    ];

    /// <summary>The reason of <paramref name="code"/>; <c>null</c> for an unknown code.</summary>
    public static SanctionReason? Find(string? code) => All.FirstOrDefault(r => r.Code == code);
}

/// <summary>
/// A moderator put a sanction on a post (E15-04, ADR-0169) or on a comment (E15-04b, ADR-0225): an internal event, published through the outbox of the
/// Moderation module with the sanction and its journal line. It carries what the author is told, so the Notifications
/// module notifies them without asking anyone; the moderator is not in it — the author hears from «Модерация».
/// </summary>
/// <param name="SanctionId">The sanction; for a purge, a new id of the action.</param>
/// <param name="PostId">The post; for a comment, the one it is under.</param>
/// <param name="AuthorAccountId">The author of the post or the comment, who is notified.</param>
/// <param name="Kind">One of <see cref="SanctionKinds"/>.</param>
/// <param name="Reason">The name of the reason (<see cref="SanctionReason.Title"/>).</param>
/// <param name="Note">The moderator's words to the author; <c>null</c> without any.</param>
/// <param name="OccurredAt">When the sanction was put.</param>
/// <param name="Rule">The point of the rules (<see cref="SanctionReason.Rule"/>); <c>null</c> for «Другое».</param>
/// <param name="CommentId">The comment; <c>null</c> for a sanction of a post.</param>
public sealed record PostSanctioned(
    Guid SanctionId,
    Guid PostId,
    Guid AuthorAccountId,
    string Kind,
    string Reason,
    string? Note,
    DateTimeOffset OccurredAt,
    string? Rule = null,
    Guid? CommentId = null);

/// <summary>A moderator lifted a sanction of a post (E15-04, ADR-0169) or a comment (ADR-0225); the author is told.</summary>
/// <param name="SanctionId">The sanction lifted.</param>
/// <param name="PostId">The post; for a comment, the one it is under.</param>
/// <param name="AuthorAccountId">The author of the post or the comment, who is notified.</param>
/// <param name="Kind">One of <see cref="SanctionKinds.Reversible"/> or <see cref="SanctionKinds.OfComments"/>.</param>
/// <param name="OccurredAt">When it was lifted.</param>
/// <param name="CommentId">The comment; <c>null</c> for a sanction of a post.</param>
public sealed record PostSanctionLifted(
    Guid SanctionId,
    Guid PostId,
    Guid AuthorAccountId,
    string Kind,
    DateTimeOffset OccurredAt,
    Guid? CommentId = null);

/// <summary>
/// A moderator took a comment or an image off in the review queue (E15-16, ADR-0190): rejected it, or hid a held
/// comment. A post is taken off by a sanction and told by <see cref="PostSanctioned"/>; this tells the author of the
/// rest, with the reason and the point of the rules, and names neither the moderator nor what put it in the queue.
/// </summary>
/// <param name="ItemId">The item of the review queue; one item notifies once.</param>
/// <param name="AuthorAccountId">The author of the content, who is notified.</param>
/// <param name="ContentKind"><see cref="SpamContentKinds.Comment"/> or <see cref="SpamContentKinds.Image"/>.</param>
/// <param name="PostId">The post of the comment; <c>null</c> for an image.</param>
/// <param name="CommentId">The comment; <c>null</c> for an image.</param>
/// <param name="Reason">The name of the reason (<see cref="SanctionReason.Title"/>).</param>
/// <param name="Rule">The point of the rules (<see cref="SanctionReason.Rule"/>).</param>
/// <param name="OccurredAt">When the moderator decided.</param>
public sealed record ContentRejected(
    Guid ItemId,
    Guid AuthorAccountId,
    string ContentKind,
    Guid? PostId,
    Guid? CommentId,
    string Reason,
    string? Rule,
    DateTimeOffset OccurredAt);

/// <summary>
/// A post blocked on a request of an authority or a court (E15-07, ADR-0191), as the Posts module shows it: who asked and
/// since when. The document the request names stays in the journal.
/// </summary>
/// <param name="Authority">Who asked, such as «Роскомнадзор» or a court.</param>
/// <param name="Since">When the block was put.</param>
public sealed record LegalBlockNotice(string Authority, DateTimeOffset Since);

/// <summary>
/// The posts blocked on a request of an authority (E15-07, ADR-0191): the Posts module answers 451 for them and tells
/// the other modules they are not there (<c>IPostDirectory</c>), the feeds and the search leave them out. The Moderation module implements it over its sanctions.
/// </summary>
public interface ILegalBlocks
{
    /// <summary>The block that holds on <paramref name="postId"/>; <c>null</c> when none does.</summary>
    Task<LegalBlockNotice?> FindAsync(Guid postId, CancellationToken cancellationToken);

    /// <summary>The posts among <paramref name="postIds"/> a block holds on, read with one query (#563).</summary>
    Task<IReadOnlySet<Guid>> AmongAsync(IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken);
}
