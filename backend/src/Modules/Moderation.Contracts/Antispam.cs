namespace Platform.Modules.Moderation.Contracts;

/// <summary>The kinds of content the antispam checks (E15-08, ADR-0172); the names are those of the review queue.</summary>
public static class SpamContentKinds
{
    public const string Post = "post";

    public const string Comment = "comment";

    /// <summary>An uploaded image the classifier held (E15-19, ADR-0187); it is not checked by the antispam itself.</summary>
    public const string Image = "image";

    /// <summary>
    /// The same text one account sent to many people in private messages (E13-09, ADR-0218): the Messages module counts
    /// and refuses it, and the queue item keeps the text, the sender and the numbers, nothing of the dialogs.
    /// </summary>
    public const string Message = "message";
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
/// <param name="AuthorPostsBefore">
/// For the first publication of a post (E15-09, ADR-0188): how many other posts of the author are published, reposts
/// aside. The first posts of a new account wait for a moderator. <c>null</c> for anything else — an edit, a comment, a
/// post published again after it was taken off — which premoderation does not concern.
/// </param>
/// <param name="ChecksRepeats">
/// Whether a repeat of the author's text counts. A post carried over from a channel's history (FR-TG-2, #232) is not
/// checked for repeats: its original was written long before, and the same text twice in an archive is no spam burst.
/// </param>
public sealed record SpamCheckRequest(
    string ContentKind,
    Guid ContentId,
    Guid PostId,
    Guid AuthorAccountId,
    string Text,
    IReadOnlyList<string> Links,
    bool MayHold = true,
    int? AuthorPostsBefore = null,
    bool ChecksRepeats = true)
{
    /// <summary>
    /// The reason of the review queue of a post held because its author is new (E15-09, ADR-0188): such a post is seen
    /// by its author alone until a moderator approves it.
    /// </summary>
    public const string PremoderationReason = "premoderation";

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
    /// A post blocked on a request of an authority (E15-07, ADR-0191) is among them too: the search leaves it out.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> HeldPostsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// How the post waits in the review queue (E15-23a, ADR-0183): its author is shown «На проверке» when it waits
    /// hidden, and a post premoderated (E15-09, ADR-0188) is seen by its author alone. A post only flagged (ADR-0181) is
    /// not held.
    /// </summary>
    Task<PostHold> PostHoldAsync(Guid postId, CancellationToken cancellationToken);
}

/// <summary>How a post waits for a moderator (ADR-0183, ADR-0188).</summary>
public enum PostHold
{
    /// <summary>It does not wait hidden: as usual, or only flagged (ADR-0181).</summary>
    None = 0,

    /// <summary>
    /// The antispam holds it (ADR-0172): out of the feeds and the search, open by its address, «На проверке» for its
    /// author.
    /// </summary>
    Held = 1,

    /// <summary>
    /// The first posts of a new account (E15-09, ADR-0188): held, and moreover seen by its author alone until approved.
    /// </summary>
    Premoderated = 2,
}
