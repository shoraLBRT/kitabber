namespace Platform.Modules.Comments;

/// <summary>Who wrote a comment (ADR-0048, FR-TG-6).</summary>
public enum CommentKind
{
    /// <summary>An account of the platform: the comment has its <c>account_id</c>.</summary>
    Native = 1,

    /// <summary>
    /// An outside author, such as a member of a Telegram channel's discussion group carried over by the bridge (E19):
    /// no account, only a name and a link. No one replies to a guest comment on the platform.
    /// </summary>
    Guest = 2,
}

/// <summary>The outside author of a guest comment (FR-TG-6).</summary>
/// <param name="Name">The name shown instead of a blog.</param>
/// <param name="Url">Where the name leads: the profile or the message in the outside service; may be missing.</param>
public sealed record GuestAuthor(string Name, Uri? Url);

/// <summary>
/// The outside message a guest comment was carried over from: the channel and the message make the import idempotent
/// (E19-04); the link to the original is optional, its date is not.
/// </summary>
/// <param name="Channel">The channel or group in the outside service.</param>
/// <param name="Message">The message in it.</param>
/// <param name="Url">The link to the original message, when there is one.</param>
/// <param name="PublishedAt">When the original message was written.</param>
public sealed record CommentSource(string Channel, string Message, Uri? Url, DateTimeOffset PublishedAt);

/// <summary>
/// A comment under a post (FR-COMMENT, ADR-0048): a reply to the post or to another comment of the same post. Its
/// place in the tree is the materialized <see cref="Path"/> — the identifiers of its ancestors and its own, root first —
/// so a whole tree or one branch is read with one query ordered by the path. The post and the author are known only by
/// their identifiers (FR-ID-1).
/// </summary>
public sealed class Comment
{
    public Guid Id { get; init; }

    public Guid PostId { get; init; }

    /// <summary>The comment this one replies to; <c>null</c> for a reply to the post itself.</summary>
    public Guid? ParentId { get; init; }

    /// <summary>The materialized path (<see cref="CommentPath"/>); its order is the order of the tree.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>The level in the tree: 1 for a reply to the post, the parent's depth plus one for a reply to a comment.</summary>
    public int Depth { get; init; }

    public CommentKind Kind { get; init; } = CommentKind.Native;

    /// <summary>The author of a native comment; <c>null</c> for a guest comment.</summary>
    public Guid? AuthorAccountId { get; init; }

    /// <summary>The name of a guest author; <c>null</c> for a native comment.</summary>
    public string? GuestName { get; private set; }

    /// <summary>Where the guest author's name leads; may be missing.</summary>
    public string? GuestUrl { get; private set; }

    /// <summary>The outside channel a guest comment came from; <c>null</c> for a native comment.</summary>
    public string? SourceChannel { get; init; }

    /// <summary>The message in <see cref="SourceChannel"/>.</summary>
    public string? SourceMessage { get; init; }

    /// <summary>The link to the original message; may be missing even for a guest comment.</summary>
    public string? SourceUrl { get; private set; }

    /// <summary>When the original message was written; <c>null</c> for a native comment.</summary>
    public DateTimeOffset? SourcePublishedAt { get; init; }

    /// <summary>The text, trimmed (<see cref="CommentRules.CleanText"/>); empty once the comment is deleted.</summary>
    public string Text { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the author last changed the text (E09-05, ADR-0059); <c>null</c> for a text never changed.</summary>
    public DateTimeOffset? EditedAt { get; private set; }

    /// <summary>
    /// When the author deleted it (E09-05, ADR-0059). A deleted comment stays only while it has replies, as the stub
    /// «Комментарий удалён» that holds their place in the tree; its text is gone.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    public bool IsDeleted => DeletedAt is not null;

    /// <summary>
    /// When the post's author pinned it at the top of the comments (E09-12, ADR-0167); <c>null</c> for a comment not
    /// pinned. Only a comment under the post itself is pinned, and a post has one: the endpoint unpins the previous one.
    /// </summary>
    public DateTimeOffset? PinnedAt { get; private set; }

    /// <summary>
    /// When the antispam held it for a moderator (E15-08, ADR-0172); <c>null</c> for a comment shown. A held comment is
    /// hidden from every read by the filter of <see cref="CommentsDbContext"/>. It is held when written
    /// (<see cref="HeldAt"/> equals <see cref="CreatedAt"/>) or after an edit.
    /// </summary>
    public DateTimeOffset? HeldAt { get; private set; }

    /// <summary>Whether it was held when written, so it was never announced.</summary>
    public bool HeldWhenWritten => HeldAt is { } held && held == CreatedAt;

    /// <summary>Holds the comment for a moderator (ADR-0172).</summary>
    public void Hold(DateTimeOffset now) => HeldAt ??= now;

    /// <summary>Shows the held comment again.</summary>
    public void Release() => HeldAt = null;

    /// <summary>
    /// When a moderator deleted it (E15-04b, ADR-0225); <c>null</c> for a comment no moderator deleted. It is deleted for
    /// every read as by its author (<see cref="DeletedAt"/>, an empty <see cref="Text"/>), and what it was waits in
    /// <see cref="ModeratedText"/> and <see cref="ModeratedPinnedAt"/>, with its attachments, for the sanction to be lifted.
    /// </summary>
    public DateTimeOffset? ModeratedAt { get; private set; }

    /// <summary>The text of a comment a moderator deleted, given back when the sanction is lifted.</summary>
    public string? ModeratedText { get; private set; }

    /// <summary>The pin of a comment a moderator deleted.</summary>
    public DateTimeOffset? ModeratedPinnedAt { get; private set; }

    /// <summary>When a moderator hid its thread (E15-04b, ADR-0225): the comment with every reply under it.</summary>
    public DateTimeOffset? ThreadHiddenAt { get; private set; }

    /// <summary>
    /// When it was hidden with its thread or with one above it (ADR-0225); <c>null</c> for a comment shown. A hidden
    /// comment is out of every read by the filter of <see cref="CommentsDbContext"/> and is otherwise unchanged.
    /// </summary>
    public DateTimeOffset? HiddenAt { get; private set; }

    /// <summary>The guest author; <c>null</c> for a native comment.</summary>
    public GuestAuthor? Guest => Kind == CommentKind.Guest && GuestName is not null
        ? new GuestAuthor(GuestName, GuestUrl is null ? null : new Uri(GuestUrl))
        : null;

    /// <summary>
    /// A new comment by the account <paramref name="authorAccountId"/> under <paramref name="postId"/>, replying to
    /// <paramref name="parent"/> or, when it is <c>null</c>, to the post. Whether the reply is allowed (the depth, a
    /// guest parent) is <see cref="CommentRules.ReplyProblem"/>, checked by the endpoint.
    /// </summary>
    public static Comment CreateNative(
        Guid authorAccountId, Guid postId, Comment? parent, string text, DateTimeOffset now, bool attached = false)
    {
        if (authorAccountId == Guid.Empty)
        {
            throw new ArgumentException("A native comment needs its author's account_id.", nameof(authorAccountId));
        }

        return Create(Guid.CreateVersion7(now), postId, parent, text, now, comment => comment with
        {
            Kind = CommentKind.Native,
            AuthorAccountId = authorAccountId,
        }, attached);
    }

    /// <summary>
    /// A comment with a given identifier and time, for the demo data whose identifiers come from the seed (ADR-0009).
    /// </summary>
    internal static Comment CreateNative(
        Guid id, Guid authorAccountId, Guid postId, Comment? parent, string text, DateTimeOffset createdAt) =>
        Create(id, postId, parent, text, createdAt, comment => comment with
        {
            Kind = CommentKind.Native,
            AuthorAccountId = authorAccountId,
        });

    /// <summary>
    /// A guest comment carried over from <paramref name="source"/> (FR-TG-6): it needs no account, only the outside
    /// author. It may reply to another guest comment, keeping the nesting of the discussion.
    /// </summary>
    public static Comment CreateGuest(
        Guid postId, Comment? parent, GuestAuthor author, CommentSource source, string text, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(author.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Message);
        return Create(Guid.CreateVersion7(createdAt), postId, parent, text, createdAt, comment => comment with
        {
            Kind = CommentKind.Guest,
            GuestName = author.Name.Trim(),
            GuestUrl = author.Url?.AbsoluteUri,
            SourceChannel = source.Channel,
            SourceMessage = source.Message,
            SourceUrl = source.Url?.AbsoluteUri,
            SourcePublishedAt = source.PublishedAt,
        });
    }

    /// <summary>
    /// The new text of the comment, trimmed (<see cref="CommentRules.CleanText"/>). Whether the author may still change
    /// it (<see cref="CommentRules.ChangeProblem"/>) is checked by the endpoint.
    /// </summary>
    public void Edit(string text, DateTimeOffset now, bool attached = false)
    {
        if (IsDeleted)
        {
            throw new InvalidOperationException("A deleted comment has no text to change.");
        }

        Text = CommentRules.CleanText(text)
            ?? (attached ? string.Empty : throw new ArgumentException("A comment needs its text.", nameof(text)));
        EditedAt = now;
    }

    /// <summary>
    /// The comment becomes the stub of its replies: its text is gone, its place in the tree stays. It is for good: of a
    /// comment a moderator deleted nothing is left to give back either (ADR-0225).
    /// </summary>
    public void Delete(DateTimeOffset now)
    {
        ModeratedAt = null;
        ModeratedText = null;
        ModeratedPinnedAt = null;
        if (IsDeleted)
        {
            return;
        }

        Text = string.Empty;
        DeletedAt = now;
        // A stub holds the place of the replies only: it is not shown at the top (ADR-0167).
        PinnedAt = null;
    }

    /// <summary>
    /// Erases a guest comment for good (E19-18, ADR-0256): on its author's request or when its channel is unlinked. It is
    /// deleted as by <see cref="Delete"/> and loses the name, the link to the profile and the link to the message: all
    /// that was personal in it. The channel and the number of the message stay: they hold no one's data, and by them the
    /// bridge knows the message and does not carry it over again. <c>false</c> for a native comment.
    /// </summary>
    public bool EraseGuest(DateTimeOffset now)
    {
        if (Kind != CommentKind.Guest)
        {
            return false;
        }

        Delete(now);
        GuestName = string.Empty;
        GuestUrl = null;
        SourceUrl = null;
        return true;
    }

    /// <summary>Whether a guest comment was erased (<see cref="EraseGuest"/>): deleted and without its author's name.</summary>
    public bool IsErasedGuest => Kind == CommentKind.Guest && IsDeleted && string.IsNullOrEmpty(GuestName);

    /// <summary>
    /// Pins the comment at the top of its post's comments (E09-12, ADR-0167). Whether it may be pinned
    /// (<see cref="CommentRules.PinProblem"/>) and who pins it are checked by the endpoint.
    /// </summary>
    public void Pin(DateTimeOffset now)
    {
        if (CommentRules.PinProblem(this) is not CommentPin.Allowed)
        {
            throw new InvalidOperationException("Only a comment under the post itself that is not deleted is pinned.");
        }

        PinnedAt ??= now;
    }

    /// <summary>Takes the pin off.</summary>
    public void Unpin() => PinnedAt = null;

    /// <summary>A moderator deletes it (E15-04b, ADR-0225): <see cref="GiveBack"/> undoes it exactly.</summary>
    public void TakeDown(DateTimeOffset now)
    {
        if (IsDeleted)
        {
            throw new InvalidOperationException("A deleted comment is not deleted again.");
        }

        var (text, pinned) = (Text, PinnedAt);
        Delete(now);
        ModeratedAt = now;
        ModeratedText = text;
        ModeratedPinnedAt = pinned;
    }

    /// <summary>
    /// The comment a moderator deleted is as it was, its pin too; that a post has one pinned comment is kept by
    /// <see cref="CommentModeration"/>.
    /// </summary>
    public void GiveBack()
    {
        if (ModeratedAt is null)
        {
            throw new InvalidOperationException("Only a comment a moderator deleted is given back.");
        }

        Text = ModeratedText ?? string.Empty;
        PinnedAt = ModeratedPinnedAt;
        DeletedAt = null;
        ModeratedAt = null;
        ModeratedText = null;
        ModeratedPinnedAt = null;
    }

    /// <summary>
    /// Hides the thread of <paramref name="root"/> (E15-04b, ADR-0225) among <paramref name="thread"/>, every comment of
    /// its top comment's thread: the root and the replies under it at any depth, the held ones too.
    /// </summary>
    public static void HideThread(IEnumerable<Comment> thread, Comment root, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(root);
        root.ThreadHiddenAt = now;
        foreach (var comment in thread.Where(c => c.IsIn(root)))
        {
            comment.HiddenAt ??= now;
        }
    }

    /// <summary>
    /// Shows the thread of <paramref name="root"/> again and gives the comments that came back: one that stands in another
    /// hidden thread, above or below the root, stays hidden with it.
    /// </summary>
    public static IReadOnlyList<Comment> ShowThread(IReadOnlyList<Comment> thread, Comment root)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(root);
        root.ThreadHiddenAt = null;
        var hidden = thread.Where(c => c.ThreadHiddenAt is not null).ToList();
        var back = thread.Where(c => c.IsIn(root) && !hidden.Any(c.IsIn)).ToList();
        back.ForEach(c => c.HiddenAt = null);
        return back;
    }

    // Whether it is `root` or stands under it: the path of a comment starts with its ancestors' paths.
    private bool IsIn(Comment root) => Path.StartsWith(root.Path, StringComparison.Ordinal);

    private static Comment Create(
        Guid id, Guid postId, Comment? parent, string text, DateTimeOffset now, Func<Fields, Fields> author, bool attached = false)
    {
        if (postId == Guid.Empty)
        {
            throw new ArgumentException("A comment needs its post.", nameof(postId));
        }

        if (parent is not null && parent.PostId != postId)
        {
            throw new ArgumentException("A reply is under the post of the comment it replies to.", nameof(parent));
        }

        var clean = CommentRules.CleanText(text)
            ?? (attached ? string.Empty : throw new ArgumentException("A comment needs its text.", nameof(text)));
        var fields = author(new Fields());
        return new Comment
        {
            Id = id,
            PostId = postId,
            ParentId = parent?.Id,
            Path = CommentPath.Of(parent?.Path, id),
            Depth = (parent?.Depth ?? 0) + 1,
            Kind = fields.Kind,
            AuthorAccountId = fields.AuthorAccountId,
            GuestName = fields.GuestName,
            GuestUrl = fields.GuestUrl,
            SourceChannel = fields.SourceChannel,
            SourceMessage = fields.SourceMessage,
            SourceUrl = fields.SourceUrl,
            SourcePublishedAt = fields.SourcePublishedAt,
            Text = clean,
            CreatedAt = now,
        };
    }

    private sealed record Fields(
        CommentKind Kind = CommentKind.Native,
        Guid? AuthorAccountId = null,
        string? GuestName = null,
        string? GuestUrl = null,
        string? SourceChannel = null,
        string? SourceMessage = null,
        string? SourceUrl = null,
        DateTimeOffset? SourcePublishedAt = null);
}
