using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>Where a post is in its life (FR-POST, ADR-0029).</summary>
public enum PostStatus
{
    /// <summary>
    /// Only its author sees it. A post that was published and then taken off (E07-08, ADR-0155) is a draft again, with
    /// its <see cref="Post.PublishedAt"/> kept: see <see cref="Post.IsUnpublished"/>.
    /// </summary>
    Draft = 1,

    /// <summary>Everyone sees it.</summary>
    Published = 2,
}

/// <summary>Where a post came from (ADR-0003, FR-TG-5).</summary>
public enum PostOrigin
{
    /// <summary>Written on the platform.</summary>
    Native = 1,

    /// <summary>Carried over from a Telegram channel by the bridge (E19).</summary>
    Telegram = 2,
}

/// <summary>
/// The message a carried-over post came from (ADR-0003): the channel and the message in it are the unique key that
/// makes the import idempotent (E19-04); the link to the original is optional, its date is not.
/// </summary>
/// <param name="Channel">The channel in the external service, for example the Telegram channel id.</param>
/// <param name="Message">The message in that channel.</param>
/// <param name="Url">The link to the original, when there is one.</param>
/// <param name="PublishedAt">When the original appeared in the channel.</param>
public sealed record PostSource(string Channel, string Message, Uri? Url, DateTimeOffset PublishedAt);

/// <summary>
/// A post (FR-POST, ADR-0029): a document of typed blocks (ADR-0023) by one author in one blog — the author's
/// personal blog or a topic. The author and the blog are known only by their identifiers (FR-ID-1, ADR-0025).
/// Deleting is soft: the row stays with <see cref="DeletedAt"/> set and no one sees it any more.
/// </summary>
public sealed class Post
{
    public Guid Id { get; init; }

    public Guid AuthorAccountId { get; init; }

    /// <summary>
    /// The person who accepted the author's invitation to write the post together (E07-13, ADR-0232); <c>null</c> without
    /// one. The post is shown in their blog too, and they edit its title and text; everything else stays the author's.
    /// Only <see cref="CoAuthorEndpoints"/> and the erasure of an account change it, in the database.
    /// </summary>
    public Guid? CoAuthorAccountId { get; private set; }

    /// <summary>The blog (a personal blog or a topic) the post is in.</summary>
    public Guid BlogId { get; private set; }

    /// <summary>The title; <c>null</c> for a short post without one (FR-EDITOR).</summary>
    public string? Title { get; private set; }

    /// <summary>The cleaned block document as JSON, exactly as <c>IBlockDocumentValidator</c> returned it.</summary>
    public string Body { get; private set; } = string.Empty;

    public PostStatus Status { get; private set; }

    /// <summary>
    /// The hashtags of the published text, lower-case (E11-08, ADR-0120): taken when the post is published and again on
    /// every edit of a published post; a draft has none, so the feed of a tag never shows it.
    /// </summary>
    public string[] Tags { get; private set; } = [];

    public PostOrigin Origin { get; init; } = PostOrigin.Native;

    /// <summary>The external channel of a carried-over post; <c>null</c> for a native one.</summary>
    public string? SourceChannel { get; init; }

    /// <summary>The message in <see cref="SourceChannel"/>; <c>null</c> for a native post.</summary>
    public string? SourceMessage { get; init; }

    /// <summary>The link to the original; may be missing even for a carried-over post.</summary>
    public string? SourceUrl { get; init; }

    /// <summary>When the original appeared in <see cref="SourceChannel"/>; <c>null</c> for a native post.</summary>
    public DateTimeOffset? SourcePublishedAt { get; init; }

    /// <summary>
    /// The post this one reposts (E10-08, ADR-0117); <c>null</c> for an ordinary post. A repost is published at once in
    /// its author's personal blog, has no title and no blocks, only <see cref="RepostText"/>, and is not edited after.
    /// </summary>
    public Guid? RepostOfPostId { get; init; }

    /// <summary>What the reposter wrote over the repost; <c>null</c> without a text and for an ordinary post.</summary>
    public string? RepostText { get; private set; }

    public bool IsRepost => RepostOfPostId is not null;

    /// <summary>
    /// The post this one replies to (E07-10, ADR-0163); <c>null</c> for a post that replies to nothing. A reply is an
    /// ordinary post of its own; deleting or taking off the original leaves it as it is, with a placeholder card.
    /// </summary>
    public Guid? ReplyToPostId { get; private set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// When the post was first published; <c>null</c> for a post never published. Taking the post off keeps it, and
    /// publishing it again does not move it (E07-08, ADR-0155).
    /// </summary>
    public DateTimeOffset? PublishedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>
    /// When the author last changed the text of a post that had been published (E07-09, ADR-0156); <c>null</c> while it
    /// is as it was first published. Readers see «изменено» by the date.
    /// </summary>
    public DateTimeOffset? EditedAt { get; private set; }

    /// <summary>
    /// When the author pinned the post at the top of their blog (E04-07, ADR-0126); <c>null</c> when it is not pinned.
    /// A blog shows one pinned post: pinning another one unpins this one (the endpoint does it).
    /// </summary>
    public DateTimeOffset? PinnedAt { get; private set; }

    /// <summary>
    /// When the editorial staff marked the post a material of the platform, «материал редакции» (E07-14, ADR-0194);
    /// <c>null</c> for an ordinary post. The mark stays while the post is taken off and back.
    /// </summary>
    public DateTimeOffset? EditorialAt { get; private set; }

    /// <summary>
    /// When the editorial staff pinned the post at the top of the main feeds, «Свежее» and «Популярное» (E07-14,
    /// ADR-0194); <c>null</c> when it is not. One post is pinned there at a time; taking the post off or deleting it takes
    /// the pin off.
    /// </summary>
    public DateTimeOffset? HomePinnedAt { get; private set; }

    /// <summary>
    /// The warning a moderator put over the post, «предупреждение от модерации» (E15-06, ADR-0198): the explanation the
    /// post page and the feed card show above the post; <c>null</c> when there is none. It stays while the post is taken
    /// off and back, and goes when a moderator takes it off or the post is erased.
    /// </summary>
    public string? ModerationWarning { get; private set; }

    /// <summary>When the warning was put or last changed; <c>null</c> when there is none.</summary>
    public DateTimeOffset? ModerationWarnedAt { get; private set; }

    /// <summary>
    /// How many people opened the post, each counted once a day (E07-06, ADR-0071). Only <see cref="ViewFlusher"/>
    /// changes it, in the database, so editing the post never overwrites it; it lags the views by one flush (ADR-0083).
    /// </summary>
    public int ViewCount { get; private set; }

    /// <summary>How many people saw the post's card in a feed, each counted once a day (E07-06, ADR-0071).</summary>
    public int ImpressionCount { get; private set; }

    /// <summary>
    /// The version of what the author wrote (E05-22, ADR-0131): 1 for a new post, one more with every edit. An edit that
    /// names an older one is refused, so two tabs of one draft never overwrite each other unseen.
    /// </summary>
    public int Revision { get; private set; } = 1;

    /// <summary>
    /// The cover the author chose for the post's card and its link preview (E05-24, ADR-0150): an image the author
    /// uploaded, checked by the endpoint; <c>null</c> without one.
    /// </summary>
    public Guid? CoverMediaId { get; private set; }

    /// <summary>Who may write comments under the post (E05-24, ADR-0150); the Comments module enforces it.</summary>
    public PostCommentPolicy CommentPolicy { get; private set; } = PostCommentPolicy.Everyone;

    /// <summary>
    /// The author asks search engines not to index the post (spec.md §6, ADR-0228): its page is marked <c>noindex</c> and it
    /// is not in the sitemap. Readers, the feeds and RSS are not affected. The blog of the post may close it too.
    /// </summary>
    public bool NoIndex { get; private set; }

    /// <summary>
    /// When a moderator took the post off (E15-04, ADR-0169); <c>null</c> otherwise. While it is set, the author cannot
    /// publish the draft: only lifting the sanction does.
    /// </summary>
    public DateTimeOffset? ModerationHeldAt { get; private set; }

    /// <summary>
    /// The topic a moderator removed the post from (E15-04, ADR-0169); the author may not move it back there while the
    /// sanction holds. <c>null</c> otherwise.
    /// </summary>
    public Guid? BarredBlogId { get; private set; }

    public bool IsDeleted => DeletedAt is not null;

    /// <summary>Whether a moderator took the post off and the author cannot publish it (ADR-0169).</summary>
    public bool IsHeldByModeration => ModerationHeldAt is not null;

    /// <summary>
    /// Whether the author took the published post off (E07-08, ADR-0155): a draft again, one that was published. Its
    /// address answers 410 to everyone but the author until it is published again.
    /// </summary>
    public bool IsUnpublished => Status == PostStatus.Draft && PublishedAt is not null;

    /// <summary>The source of a carried-over post; <c>null</c> for a native one.</summary>
    public PostSource? Source => SourceChannel is not null && SourceMessage is not null && SourcePublishedAt is { } at
        ? new PostSource(SourceChannel, SourceMessage, SourceUrl is null ? null : new Uri(SourceUrl), at)
        : null;

    /// <summary>A new native draft by <paramref name="authorAccountId"/> in <paramref name="blogId"/>.</summary>
    /// <param name="body">The cleaned block document as JSON.</param>
    public static Post CreateDraft(Guid authorAccountId, Guid blogId, string? title, string body, DateTimeOffset now) =>
        Create(Guid.CreateVersion7(now), authorAccountId, blogId, title, body, now, source: null);

    /// <summary>
    /// A native draft with a given identifier: for the demo data, whose identifiers come from the seed (ADR-0009), and
    /// for a new post whose polls are saved under its id before it (ADR-0146).
    /// </summary>
    internal static Post CreateDraft(Guid id, Guid authorAccountId, Guid blogId, string? title, string body, DateTimeOffset now) =>
        Create(id, authorAccountId, blogId, title, body, now, source: null);

    /// <summary>A new draft carried over from <paramref name="source"/> (ADR-0003): its origin is Telegram.</summary>
    public static Post CreateImported(
        Guid authorAccountId, Guid blogId, string? title, string body, PostSource source, DateTimeOffset now) =>
        CreateImported(Guid.CreateVersion7(now), authorAccountId, blogId, title, body, source, now);

    /// <summary>
    /// A draft carried over from <paramref name="source"/> with a given identifier: the import of a channel saves the
    /// polls of the post under it first (ADR-0146, ADR-0241).
    /// </summary>
    internal static Post CreateImported(
        Guid id, Guid authorAccountId, Guid blogId, string? title, string body, PostSource source, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Message);
        return Create(id, authorAccountId, blogId, title, body, now, source);
    }

    /// <summary>The body of a repost: a block document without blocks (ADR-0023).</summary>
    public const string EmptyBody = """{"version":1,"blocks":[]}""";

    /// <summary>
    /// A repost of <paramref name="originalPostId"/> by <paramref name="authorAccountId"/> in their personal blog
    /// (E10-08, ADR-0117): published at once, with the text cleaned by <see cref="PostRules.CleanRepostText"/>.
    /// </summary>
    public static Post CreateRepost(
        Guid authorAccountId, Guid blogId, Guid originalPostId, string? text, DateTimeOffset now)
    {
        if (originalPostId == Guid.Empty)
        {
            throw new ArgumentException("A repost needs the post it reposts.", nameof(originalPostId));
        }

        var post = Create(
            Guid.CreateVersion7(now),
            authorAccountId,
            blogId,
            title: null,
            EmptyBody,
            now,
            source: null,
            originalPostId,
            PostRules.CleanRepostText(text));
        post.Publish(now);
        return post;
    }

    /// <summary>Replaces the blog, the title and the body.</summary>
    public void Edit(Guid blogId, string? title, string body, DateTimeOffset now)
    {
        EnsureNotDeleted();
        if (IsRepost)
        {
            throw new InvalidOperationException("A repost is not edited.");
        }

        EnsureBlog(blogId);
        if (blogId != BlogId)
        {
            // A post pinned in its blog is not pinned in another one (ADR-0126).
            PinnedAt = null;
        }

        BlogId = blogId;
        Title = PostRules.CleanTitle(title);
        Body = EnsureBody(body);
        UpdatedAt = now;
        Revision++;
        if (PublishedAt is not null)
        {
            // Readers were shown another text (ADR-0156), also when it is edited while taken off.
            EditedAt = now;
        }

        if (Status == PostStatus.Published)
        {
            Tags = [.. Hashtags.OfBody(Body)];
        }
    }

    /// <summary>
    /// Sets the settings of publishing (E05-24, ADR-0150): the cover, <c>null</c> for none, who may comment, and
    /// whether search engines are asked not to index the post (ADR-0228). The endpoint checks first that the cover is an
    /// image of the author's; a repost has none of them.
    /// </summary>
    public void Configure(Guid? coverMediaId, PostCommentPolicy commentPolicy, bool noIndex = false)
    {
        EnsureNotDeleted();
        if (IsRepost)
        {
            throw new InvalidOperationException("A repost is not edited.");
        }

        if (!Enum.IsDefined(commentPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(commentPolicy), commentPolicy, "Unknown comment policy.");
        }

        CoverMediaId = coverMediaId == Guid.Empty ? null : coverMediaId;
        CommentPolicy = commentPolicy;
        NoIndex = noIndex;
    }

    /// <summary>
    /// Makes the new draft a reply to <paramref name="originalPostId"/> (E07-10, ADR-0163). The endpoint checks first
    /// that the original is a published post and not a repost; the target is set once, when the draft is created.
    /// </summary>
    public void ReplyTo(Guid originalPostId)
    {
        EnsureNotDeleted();
        if (IsRepost || originalPostId == Id || originalPostId == Guid.Empty)
        {
            throw new InvalidOperationException("A repost replies to nothing, and a post does not reply to itself.");
        }

        ReplyToPostId = originalPostId;
    }

    /// <summary>
    /// Makes the post visible to everyone; publishing again changes nothing. The checks before publishing (an empty
    /// post, the size limits) are <see cref="PostChecks"/>, run by the endpoint (ADR-0046). Publishing is a new
    /// revision: an autosave of the draft from another tab is then refused instead of editing the post live (ADR-0131).
    /// Publishing a post that was taken off keeps the date of its first publication (E07-08, ADR-0155).
    /// </summary>
    public void Publish(DateTimeOffset now)
    {
        EnsureNotDeleted();
        if (Status == PostStatus.Published)
        {
            return;
        }

        Status = PostStatus.Published;
        Tags = [.. Hashtags.OfBody(Body)];
        PublishedAt ??= now;
        UpdatedAt = now;
        Revision++;
    }

    /// <summary>
    /// Publishes a post carried over from a channel's history under the date of its original (FR-TG-2, ADR-0241): it
    /// takes its place among the author's posts of that time instead of rising in the feeds as a new one. Publishing
    /// again changes nothing.
    /// </summary>
    public void PublishImported(DateTimeOffset now)
    {
        EnsureNotDeleted();
        if (Source is not { } source)
        {
            throw new InvalidOperationException("Only a carried-over post keeps the date of its original.");
        }

        if (Status == PostStatus.Published)
        {
            return;
        }

        Status = PostStatus.Published;
        Tags = [.. Hashtags.OfBody(Body)];
        PublishedAt ??= source.PublishedAt;
        UpdatedAt = now;
        Revision++;
    }

    /// <summary>
    /// Takes the published post off (E07-08, ADR-0155): it is the author's draft again, with its address and the date
    /// of its first publication kept; like any draft it has no tags, so it leaves every feed, and it loses its pin.
    /// Taking off a post that is not published changes nothing; a repost is only deleted.
    /// </summary>
    public void Unpublish(DateTimeOffset now)
    {
        EnsureNotDeleted();
        if (IsRepost)
        {
            throw new InvalidOperationException("A repost is only deleted.");
        }

        if (Status != PostStatus.Published)
        {
            return;
        }

        Status = PostStatus.Draft;
        Tags = [];
        PinnedAt = null;
        HomePinnedAt = null;
        UpdatedAt = now;
        Revision++;
    }

    /// <summary>Deletes the post softly; deleting it again changes nothing.</summary>
    public void Delete(DateTimeOffset now)
    {
        DeletedAt ??= now;
        PinnedAt = null;
        HomePinnedAt = null;
    }

    /// <summary>
    /// A moderator takes the published post off (E15-04, ADR-0169): as <see cref="Unpublish"/>, and the author cannot
    /// publish it until <see cref="Release"/>.
    /// </summary>
    public void Hold(DateTimeOffset now)
    {
        Unpublish(now);
        ModerationHeldAt ??= now;
    }

    /// <summary>Lifts the hold of a moderator; the caller publishes the post again.</summary>
    public void Release() => ModerationHeldAt = null;

    /// <summary>Brings back a post deleted softly (E15-04, ADR-0169).</summary>
    public void Restore() => DeletedAt = null;

    /// <summary>
    /// The administration merged the topic <paramref name="fromTopicId"/> into <paramref name="intoTopicId"/> (E15-12,
    /// ADR-0176): a post of the topic moves there, unpinned, and a bar from the topic becomes a bar from the other one.
    /// Returns whether anything changed; a change is a new revision.
    /// </summary>
    public bool MoveOnTopicMerge(Guid fromTopicId, Guid intoTopicId, DateTimeOffset now)
    {
        EnsureBlog(intoTopicId);
        var moved = false;
        if (BlogId == fromTopicId)
        {
            PinnedAt = null;
            BlogId = intoTopicId;
            moved = true;
        }

        if (BarredBlogId == fromTopicId)
        {
            BarredBlogId = intoTopicId;
            moved = true;
        }

        if (moved)
        {
            UpdatedAt = now;
            Revision++;
        }

        return moved;
    }

    /// <summary>
    /// A moderator moves the post into <paramref name="blogId"/> (E15-04, ADR-0169) and bars the author from moving it
    /// into <paramref name="barredBlogId"/>; a new revision, so an editor open on the old one saves nothing over it.
    /// </summary>
    public void MoveByModeration(Guid blogId, Guid? barredBlogId, DateTimeOffset now)
    {
        EnsureBlog(blogId);
        if (blogId != BlogId)
        {
            PinnedAt = null;
            BlogId = blogId;
        }

        BarredBlogId = barredBlogId;
        UpdatedAt = now;
        Revision++;
    }

    /// <summary>
    /// Erases the post for good (E15-04, ADR-0169): deleted, without its title, text, tags and cover. The caller removes
    /// its versions; nothing brings it back.
    /// </summary>
    public void Purge(DateTimeOffset now)
    {
        DeletedAt ??= now;
        PinnedAt = null;
        HomePinnedAt = null;
        EditorialAt = null;
        ModerationWarning = null;
        ModerationWarnedAt = null;
        Title = null;
        Body = EmptyBody;
        RepostText = null;
        Tags = [];
        CoverMediaId = null;
        CoAuthorAccountId = null;
        ModerationHeldAt = null;
        BarredBlogId = null;
        UpdatedAt = now;
        Revision++;
    }

    /// <summary>
    /// Pins the published post at the top of its blog (E04-07, ADR-0126); pinning it again keeps the first time. Who may
    /// pin which post is <see cref="PostRules.PinRefusalOf"/>, checked by the endpoint.
    /// </summary>
    public void Pin(DateTimeOffset now)
    {
        EnsureNotDeleted();
        if (Status != PostStatus.Published)
        {
            throw new InvalidOperationException("Only a published post is pinned.");
        }

        PinnedAt ??= now;
    }

    /// <summary>Takes the pin off; unpinning a post that is not pinned changes nothing.</summary>
    public void Unpin() => PinnedAt = null;

    /// <summary>
    /// Marks the post a material of the platform (E07-14, ADR-0194) or takes the mark off; marking it again keeps the
    /// first time. A deleted post and a repost are not marked.
    /// </summary>
    public void MarkEditorial(bool editorial, DateTimeOffset now)
    {
        if (!editorial)
        {
            EditorialAt = null;
            return;
        }

        EnsureNotDeleted();
        if (IsRepost)
        {
            throw new InvalidOperationException("A repost is not a material of the platform.");
        }

        EditorialAt ??= now;
    }

    /// <summary>
    /// Puts the moderation warning <paramref name="warning"/> over the post (E15-06, ADR-0198), replacing the one there,
    /// or takes it off (<c>null</c>). A deleted post and a repost are not warned; the text is the caller's to check.
    /// </summary>
    public void Warn(string? warning, DateTimeOffset now)
    {
        if (warning is null)
        {
            ModerationWarning = null;
            ModerationWarnedAt = null;
            return;
        }

        EnsureNotDeleted();
        if (IsRepost)
        {
            throw new InvalidOperationException("A repost is not warned: its original is.");
        }

        if (ModerationWarning != warning)
        {
            ModerationWarning = warning;
            ModerationWarnedAt = now;
        }
    }

    /// <summary>
    /// Pins the published post at the top of the main feeds (E07-14, ADR-0194); pinning it again keeps the first time.
    /// The caller takes the pin off the one pinned before.
    /// </summary>
    public void PinOnHome(DateTimeOffset now)
    {
        EnsureNotDeleted();
        if (Status != PostStatus.Published || IsRepost)
        {
            throw new InvalidOperationException("Only a published post that is not a repost is pinned on the main feeds.");
        }

        HomePinnedAt ??= now;
    }

    /// <summary>Takes the pin on the main feeds off; it changes nothing for a post not pinned there.</summary>
    public void UnpinFromHome() => HomePinnedAt = null;

    private static Post Create(
        Guid id,
        Guid authorAccountId,
        Guid blogId,
        string? title,
        string body,
        DateTimeOffset now,
        PostSource? source,
        Guid? repostOf = null,
        string? repostText = null)
    {
        if (authorAccountId == Guid.Empty)
        {
            throw new ArgumentException("A post needs its author's account_id.", nameof(authorAccountId));
        }

        EnsureBlog(blogId);
        return new Post
        {
            Id = id,
            AuthorAccountId = authorAccountId,
            BlogId = blogId,
            Title = PostRules.CleanTitle(title),
            Body = EnsureBody(body),
            Status = PostStatus.Draft,
            Origin = source is null ? PostOrigin.Native : PostOrigin.Telegram,
            SourceChannel = source?.Channel,
            SourceMessage = source?.Message,
            SourceUrl = source?.Url?.AbsoluteUri,
            SourcePublishedAt = source?.PublishedAt,
            RepostOfPostId = repostOf,
            RepostText = repostText,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    private static void EnsureBlog(Guid blogId)
    {
        if (blogId == Guid.Empty)
        {
            throw new ArgumentException("A post needs its blog.", nameof(blogId));
        }
    }

    private static string EnsureBody(string body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        return body;
    }

    private void EnsureNotDeleted()
    {
        if (IsDeleted)
        {
            throw new InvalidOperationException("A deleted post cannot change.");
        }
    }
}
