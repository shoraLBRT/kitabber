namespace Platform.Modules.Moderation.Contracts;

/// <summary>The kinds of content the antispam checks (E15-08, ADR-0172); the names are those of the review queue.</summary>
public static class SpamContentKinds
{
    public const string Post = "post";

    public const string Comment = "comment";

    /// <summary>An uploaded image the classifier held (E15-19, ADR-0187); it is not checked by the antispam itself.</summary>
    public const string Image = "image";
}

/// <summary>What the antispam answers about a piece of content (E15-08, ADR-0172).</summary>
public enum SpamVerdictKind
{
    /// <summary>Nothing matched: the content goes as usual.</summary>
    Clean = 1,

    /// <summary>
    /// The content goes, but waits for a moderator: a post leaves the feeds and tells no one, a comment is hidden.
    /// </summary>
    Review = 2,

    /// <summary>The content is refused with <see cref="SpamVerdict.Code"/> and a neutral message.</summary>
    Reject = 3,

    /// <summary>
    /// The content goes as usual, visible and in the feeds, but a moderator looks at it in the review queue (#540,
    /// ADR-0181): for the caller it is the same as <see cref="Clean"/>.
    /// </summary>
    Flag = 4,
}

/// <summary>The answer of <see cref="ISpamCheck.CheckAsync"/>.</summary>
/// <param name="Kind">Clean, flagged, to review or rejected.</param>
/// <param name="Code">
/// For a rejection, <see cref="SpamVerdict.SpamRejectedCode"/> or <see cref="SpamVerdict.DuplicateCode"/>; otherwise
/// <c>null</c>.
/// </param>
/// <param name="Reasons">What matched, for the moderator's queue; never shown to the author.</param>
public sealed record SpamVerdict(SpamVerdictKind Kind, string? Code, IReadOnlyList<string> Reasons)
{
    /// <summary>The code of a refusal by the lists (stop words, spam domains, shorteners set to «reject»).</summary>
    public const string SpamRejectedCode = "moderation.spam_rejected";

    /// <summary>The code of a refusal of the same text the author has just written elsewhere.</summary>
    public const string DuplicateCode = "moderation.duplicate";

    /// <summary>The neutral message of a refusal: what matched is never said, so the lists do not leak.</summary>
    public const string RejectedMessage = "Публикация отклонена автоматической проверкой. Измените текст и попробуйте ещё раз.";

    /// <summary>The neutral message of a refusal of a repeated text.</summary>
    public const string DuplicateMessage = "Такой же текст уже опубликован недавно. Не повторяйте его.";

    public static SpamVerdict Clean { get; } = new(SpamVerdictKind.Clean, null, []);

    public bool IsRejected => Kind == SpamVerdictKind.Reject;

    public bool IsHeld => Kind == SpamVerdictKind.Review;

    /// <summary>Whether the content goes visible but waits for a moderator's look (#540, ADR-0181).</summary>
    public bool IsFlagged => Kind == SpamVerdictKind.Flag;

    /// <summary>The neutral message of a refusal, by its code.</summary>
    public string Message => Code == DuplicateCode ? DuplicateMessage : RejectedMessage;
}

/// <summary>A piece of content to check before it is published or saved (E15-08, ADR-0172).</summary>
/// <param name="ContentKind">One of <see cref="SpamContentKinds"/>.</param>
/// <param name="ContentId">The post or the comment.</param>
/// <param name="PostId">The post: the post itself, or the one the comment is under.</param>
/// <param name="AuthorAccountId">
/// The author; <see cref="GuestAuthor"/> for a guest comment, whose author has no account (FR-TG-6, ADR-0173): such
/// content is checked by the lists and the vocabulary filter, not for repeats.
/// </param>
/// <param name="Text">The plain text: a post's title and blocks, a comment's text.</param>
/// <param name="Links">The addresses the content links to beyond its text (a post's links and embeds).</param>
/// <param name="MayHold">
/// Whether the content may wait for a moderator. When it may not (an edit of a comment with replies: a hidden node in
/// the middle of a branch breaks the tree), a verdict «to review» becomes a rejection.
/// </param>
public sealed record SpamCheckRequest(
    string ContentKind,
    Guid ContentId,
    Guid PostId,
    Guid AuthorAccountId,
    string Text,
    IReadOnlyList<string> Links,
    bool MayHold = true)
{
    /// <summary>
    /// The author of a guest comment (FR-TG-6): no account. The Telegram bridge (E19) passes it when it carries a guest
    /// comment over; the review queue shows such an item without an author.
    /// </summary>
    public static readonly Guid GuestAuthor = Guid.Empty;
}

/// <summary>
/// The antispam of the platform (E15-08, ADR-0172): stop words and phrases, spam domains, link shorteners and repeated
/// texts. The Moderation module implements it; Posts calls it before publishing a draft and saving an edit of a
/// published post (a rollback to a version too), Comments before writing and editing a comment. The rules are the same
/// for everyone: moderators and admins are checked too.
/// <para>
/// The check also records its result in the Moderation module: the fingerprint of content it lets through (rejected
/// content leaves none), and the queue item of content it sends to review. It is therefore called last, right before
/// the caller saves.
/// </para>
/// </summary>
public interface ISpamCheck
{
    Task<SpamVerdict> CheckAsync(SpamCheckRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The content the antispam holds for a moderator (E15-23, ADR-0179): the Search module leaves a held post out of the
/// search until a moderator approves it, as the feeds do (ADR-0172). The Moderation module implements it over its
/// review queue.
/// </summary>
public interface IHeldContent
{
    /// <summary>
    /// The posts waiting hidden in the review queue; a post only flagged (#540, ADR-0181) waits visible and is not one.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> HeldPostsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether the post waits hidden in the review queue (E15-23a, ADR-0183): its author is shown «На проверке». A post
    /// only flagged (ADR-0181) is not held.
    /// </summary>
    Task<bool> IsPostHeldAsync(Guid postId, CancellationToken cancellationToken);
}
