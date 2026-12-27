namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// Who may write comments under a post (E05-24, ADR-0150), chosen by its author among the post's settings. The author
/// always may; the comments already written stay shown whatever the choice.
/// </summary>
public enum PostCommentPolicy
{
    /// <summary>Everyone who may comment at all.</summary>
    Everyone = 1,

    /// <summary>Only the subscribers of the author's personal blog.</summary>
    Subscribers = 2,

    /// <summary>No one but the author.</summary>
    Nobody = 3,
}

/// <summary>A published post as other modules see it.</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="BlogId">The blog (a personal blog or a topic) it is in.</param>
/// <param name="AuthorAccountId">Its author.</param>
/// <param name="CommentPolicy">Who may write comments under it (E05-24, ADR-0150); the Comments module enforces it.</param>
public sealed record PostSummary(
    Guid Id, Guid BlogId, Guid AuthorAccountId, PostCommentPolicy CommentPolicy = PostCommentPolicy.Everyone);

/// <summary>What a link to a published post needs (E08-12): its address and the words it is shown by.</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="BlogId">The blog (a personal blog or a topic) it is in; the address by it leads to the canonical one.</param>
/// <param name="Title">Its title; <c>null</c> for a post without one, such as a quick post.</param>
/// <param name="Slug">The slug of its address; <c>null</c> when the title gives none.</param>
/// <param name="AuthorAccountId">Its author: a guest is not shown a post its author keeps from guests (ADR-0128).</param>
public sealed record PostHeadline(Guid Id, Guid BlogId, string? Title, string? Slug, Guid AuthorAccountId = default);

/// <summary>
/// A published post blocked on a request of an authority (ADR-0191), as another module answers for it (#563): 451 with
/// <see cref="Code"/>, who asked and since when, the same as the post itself.
/// </summary>
/// <param name="Authority">Who asked, such as a court.</param>
/// <param name="Since">When the block was put.</param>
public sealed record PostLegalBlock(string Authority, DateTimeOffset Since)
{
    /// <summary>The code of the 451 problem.</summary>
    public const string Code = "posts.legal_block";
}

/// <summary>
/// The posts other modules may ask about (ADR-0048): the Posts module implements it over its own tables, so the caller
/// never reads the schema <c>posts</c>. A post blocked on a request of an authority (ADR-0191), and a repost of one, is
/// not published for any of these reads until the block is lifted (#563).
/// </summary>
public interface IPostDirectory
{
    /// <summary>
    /// The published post <paramref name="postId"/>, or <c>null</c> when there is none: unknown, a draft, deleted or blocked by law.
    /// A post no one but its author may see is not there for other modules.
    /// </summary>
    Task<PostSummary?> FindPublishedAsync(Guid postId, CancellationToken cancellationToken);

    /// <summary>
    /// The block that keeps the published post <paramref name="postId"/> out of <see cref="FindPublishedAsync"/>;
    /// <c>null</c> when none does: an address that gives the post's content away answers 451 with it instead of 404.
    /// </summary>
    Task<PostLegalBlock?> FindLegalBlockAsync(Guid postId, CancellationToken cancellationToken) =>
        Task.FromResult<PostLegalBlock?>(null);

    /// <summary>
    /// The published posts among <paramref name="postIds"/>, by id, read with one query (E08-12); a post that is not
    /// published (unknown, a draft or deleted) is missing in the result.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, PostHeadline>> PublishedHeadlinesAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken);

    /// <summary>
    /// The identifiers of the published posts of the blog <paramref name="blogId"/> — a topic or a personal blog — read
    /// with one query (E09-15, ADR-0114): the tab «Комментарии» of a topic lists the comments under them. Empty for a
    /// blog without published posts or one that does not exist.
    /// </summary>
    Task<IReadOnlyList<Guid>> PublishedPostIdsAsync(Guid blogId, CancellationToken cancellationToken);

    /// <summary>
    /// The author of each post of <paramref name="postIds"/> that exists in any state — published, a draft or deleted —
    /// by the post's id, read with one query (E10-06, ADR-0185): the karma of an author counts the rating of their
    /// content whatever became of it. A post erased for good is missing in the result.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, Guid>> AuthorsAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken);

    /// <summary>
    /// The post carried over from the message <paramref name="message"/> of the Telegram channel <paramref name="channel"/>
    /// (ADR-0237), in any state but deleted — a proposal is the author's draft until published (ADR-0242); <c>null</c>
    /// when the message is not on the platform. Guest comments go under it (FR-TG-6, ADR-0245).
    /// </summary>
    Task<Guid?> FindTelegramPostAsync(string channel, string message, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(null);
}

/// <summary>What other modules' demo data may rely on (ADR-0009): the demo posts the Posts seeder writes.</summary>
public static class PostsDemo
{
    /// <summary>The kind of the demo posts' identifiers in <c>SeedData.Id</c>; every demo post is published.</summary>
    public const string PostKind = "post";

    /// <summary>How many demo posts each step of <c>SeedData.Scale</c> has: <c>SeedData.Id(PostKind, 0 .. Count - 1)</c>, two per demo account,
    /// the even one in the author's personal blog and the odd one in a demo topic.</summary>
    public const int Count = 40;
}
