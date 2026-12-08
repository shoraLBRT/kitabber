using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>Who may do what with a post (FR-POST, ADR-0029), and how its fields are cleaned.</summary>
public static class PostRules
{
    /// <summary>The title trimmed; an empty or blank one becomes <c>null</c> (a short post, FR-EDITOR).</summary>
    public static string? CleanTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? null : title.Trim();

    /// <summary>The names of <see cref="PostCommentPolicy"/> in the API (E05-24, ADR-0150).</summary>
    public static readonly IReadOnlyDictionary<PostCommentPolicy, string> CommentPolicyNames =
        new Dictionary<PostCommentPolicy, string>
        {
            [PostCommentPolicy.Everyone] = "everyone",
            [PostCommentPolicy.Subscribers] = "subscribers",
            [PostCommentPolicy.Nobody] = "nobody",
        };

    /// <summary>
    /// The policy named <paramref name="name"/> (<c>everyone</c>, <c>subscribers</c> or <c>nobody</c>, any case);
    /// <c>null</c> for any other name.
    /// </summary>
    public static PostCommentPolicy? CommentPolicyOf(string? name)
    {
        foreach (var (policy, known) in CommentPolicyNames)
        {
            if (string.Equals(known, name?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return policy;
            }
        }

        return null;
    }

    /// <summary>The policy a new post takes from the blog's default <paramref name="policy"/> (ADR-0166).</summary>
    public static PostCommentPolicy CommentPolicyOf(BlogCommentPolicy policy) => policy switch
    {
        BlogCommentPolicy.Subscribers => PostCommentPolicy.Subscribers,
        BlogCommentPolicy.Nobody => PostCommentPolicy.Nobody,
        _ => PostCommentPolicy.Everyone,
    };

    /// <summary>The longest text over a repost, in characters (E10-08, ADR-0117).</summary>
    public const int RepostTextMaxLength = 1000;

    /// <summary>The text over a repost trimmed; an empty or blank one becomes <c>null</c> (a repost without a text).</summary>
    public static string? CleanRepostText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// Why <paramref name="accountId"/> may not repost <paramref name="original"/>, or <c>null</c> when they may
    /// (E10-08, ADR-0117): only a published post of someone else is reposted, with a text of at most
    /// <see cref="RepostTextMaxLength"/> characters. A repost is not reposted itself: the endpoint reposts its original.
    /// </summary>
    public static RepostRefusal? RepostRefusalOf(Post original, Guid accountId, string? text)
    {
        ArgumentNullException.ThrowIfNull(original);
        return original.IsDeleted || original.Status != PostStatus.Published || original.IsRepost
                ? RepostRefusal.NotFound
            : original.AuthorAccountId == accountId || original.CoAuthorAccountId == accountId ? RepostRefusal.OwnPost
            : CleanRepostText(text)?.Length > RepostTextMaxLength ? RepostRefusal.TextTooLong
            : null;
    }

    /// <summary>
    /// Whether <paramref name="accountId"/> may put a post in <paramref name="blog"/>: a personal blog takes posts of
    /// its owner only, a topic takes posts of any signed-in account (the rules of a topic are E11, #186).
    /// </summary>
    public static bool MayPostIn(BlogSummary blog, Guid accountId)
    {
        ArgumentNullException.ThrowIfNull(blog);
        return blog.Kind == BlogKind.Topic || blog.OwnerAccountId == accountId;
    }

    /// <summary>
    /// Why <paramref name="accountId"/> may not pin <paramref name="post"/> at the top of its blog, or <c>null</c> when
    /// they may (E04-07, FR-PROFILE, ADR-0126): only the author pins, only a published post, and only in their own
    /// personal blog (pinning in a topic is the topic's moderators', E11-09). <paramref name="blog"/> is the post's blog.
    /// </summary>
    public static PinRefusal? PinRefusalOf(Post post, Guid accountId, BlogSummary? blog)
    {
        ArgumentNullException.ThrowIfNull(post);
        return !MaySee(post, accountId) ? PinRefusal.NotFound
            : post.AuthorAccountId != accountId ? PinRefusal.NotAuthor
            : post.Status != PostStatus.Published ? PinRefusal.NotPublished
            : blog is null || blog.Kind != BlogKind.Personal || blog.OwnerAccountId != accountId
                ? PinRefusal.NotOwnBlog
            : null;
    }

    /// <summary>Whether <paramref name="accountId"/> sees <paramref name="post"/>: a draft only its author, a published post everyone.</summary>
    public static bool MaySee(Post post, Guid? accountId)
    {
        ArgumentNullException.ThrowIfNull(post);
        return !post.IsDeleted && (post.Status == PostStatus.Published || post.AuthorAccountId == accountId);
    }

    /// <summary>
    /// Whether <paramref name="post"/> is gone for <paramref name="accountId"/> (E07-08, ADR-0155): its author took it
    /// off, so its address answers 410 to everyone else, a guest too, and search engines drop it. The author still
    /// sees it as a draft.
    /// </summary>
    public static bool IsGoneFor(Post post, Guid? accountId)
    {
        ArgumentNullException.ThrowIfNull(post);
        return !post.IsDeleted && post.IsUnpublished && post.AuthorAccountId != accountId;
    }

    /// <summary>
    /// Whether <paramref name="accountId"/> may edit the title and the text of <paramref name="post"/> (E07-13, ADR-0232):
    /// its author always, its co-author while it is published — a post taken off is the author's draft again.
    /// </summary>
    public static bool MayEdit(Post post, Guid accountId)
    {
        ArgumentNullException.ThrowIfNull(post);
        return MayChange(post, accountId)
            || (!post.IsDeleted && post.Status == PostStatus.Published && post.CoAuthorAccountId == accountId);
    }

    /// <summary>Whether <paramref name="accountId"/> may edit or delete <paramref name="post"/>: only its author.</summary>
    public static bool MayChange(Post post, Guid accountId)
    {
        ArgumentNullException.ThrowIfNull(post);
        return !post.IsDeleted && post.AuthorAccountId == accountId;
    }
}

/// <summary>Why pinning a post is refused (E04-07, ADR-0126).</summary>
public enum PinRefusal
{
    /// <summary>The post is not there for the reader: deleted, or someone else's draft.</summary>
    NotFound = 1,

    /// <summary>Someone else's post.</summary>
    NotAuthor = 2,

    /// <summary>A draft: only a published post is pinned.</summary>
    NotPublished = 3,

    /// <summary>The post is not in its author's personal blog (it is in a topic).</summary>
    NotOwnBlog = 4,
}

/// <summary>Why a repost is refused (E10-08, ADR-0117).</summary>
public enum RepostRefusal
{
    /// <summary>The post is not there to repost: deleted, a draft, or a repost itself.</summary>
    NotFound = 1,

    /// <summary>One's own post is not reposted.</summary>
    OwnPost = 2,

    /// <summary>The text is longer than <see cref="PostRules.RepostTextMaxLength"/>.</summary>
    TextTooLong = 3,
}
