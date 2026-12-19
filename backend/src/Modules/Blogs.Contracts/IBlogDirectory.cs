using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Blogs.Contracts;

/// <summary>What a blog is, as other modules see it (ADR-0025).</summary>
public enum BlogKind
{
    /// <summary>The personal blog of an account: only its owner posts in it.</summary>
    Personal = 1,

    /// <summary>A topic: many authors post in it.</summary>
    Topic = 2,
}

/// <summary>A blog as other modules see it.</summary>
/// <param name="Id">The blog's identifier.</param>
/// <param name="Kind">A personal blog or a topic.</param>
/// <param name="OwnerAccountId">
/// The owner of the personal blog or of the topic (ADR-0082); <c>null</c> only for a topic made before owners came.
/// </param>
/// <param name="Hidden">
/// The owner hid the profile (E04-10, ADR-0128): a guest gets neither the blog's posts tab, nor its comments tab, nor its
/// lists. Only a personal blog is ever hidden.
/// </param>
/// <param name="PostsHiddenFromGuests">
/// The profile is hidden and «показывать посты всем» is off (ADR-0128): a guest sees none of the owner's posts.
/// </param>
/// <param name="CommentDefault">
/// «Кто может комментировать по умолчанию» of a personal blog (E09-14, ADR-0166): what a new post of its owner starts
/// with. A topic has none and says <see cref="BlogCommentPolicy.Everyone"/>.
/// </param>
/// <param name="TopicHidden">
/// The administration hid the topic or merged it into another (E15-12, ADR-0176): nobody posts in it any more.
/// </param>
public sealed record BlogSummary(
    Guid Id,
    BlogKind Kind,
    Guid? OwnerAccountId,
    bool Hidden = false,
    bool PostsHiddenFromGuests = false,
    BlogCommentPolicy CommentDefault = BlogCommentPolicy.Everyone,
    bool TopicHidden = false);

/// <summary>
/// Who may comment on the new posts of a personal blog by default (E09-14, FR-PROFILE, ADR-0166). Only a default: every
/// post keeps its own choice (ADR-0150), which its author may change.
/// </summary>
public enum BlogCommentPolicy
{
    /// <summary>Everyone who may comment at all.</summary>
    Everyone = 1,

    /// <summary>Only the subscribers of the personal blog.</summary>
    Subscribers = 2,

    /// <summary>No one but the author.</summary>
    Nobody = 3,
}

/// <summary>A blog as a card shows it, such as the author or the topic of a post in a feed (ADR-0052).</summary>
/// <param name="Id">The blog's identifier.</param>
/// <param name="Kind">A personal blog or a topic.</param>
/// <param name="OwnerAccountId">
/// The owner of the personal blog or of the topic (ADR-0082); <c>null</c> only for a topic made before owners came.
/// </param>
/// <param name="Name">The blog's name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
/// <param name="AvatarSources">The avatar for every screen density, narrowest first; empty without an avatar.</param>
/// <param name="Verified">
/// The administration marked the personal blog as authentic (E16-09, ADR-0259): the card shows the mark beside the name.
/// </param>
public sealed record BlogCard(
    Guid Id,
    BlogKind Kind,
    Guid? OwnerAccountId,
    string? Name,
    string? Nickname,
    IReadOnlyList<ImageSource> AvatarSources,
    bool Verified = false);

/// <summary>What the public address of a blog's page is built from (E17-02, ADR-0208); the site builds it.</summary>
/// <param name="Id">The blog's identifier: the address of a blog without a nickname.</param>
/// <param name="Type"><c>personal</c> (<c>/u/&lt;nickname&gt;</c>) or <c>topic</c> (<c>/&lt;nickname&gt;</c>).</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
public sealed record BlogAddress(Guid Id, string Type, string? Nickname);

/// <summary>
/// The blogs other modules may ask about (ADR-0029): the Blogs module implements it over its own tables, so the
/// caller never reads the schema <c>blogs</c>.
/// </summary>
public interface IBlogDirectory
{
    /// <summary>The blog <paramref name="blogId"/>, or <c>null</c> when there is none.</summary>
    Task<BlogSummary?> FindAsync(Guid blogId, CancellationToken cancellationToken);

    /// <summary>The personal blog of <paramref name="accountId"/>, created and saved now when it is still missing.</summary>
    Task<BlogSummary> EnsurePersonalBlogAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// The cards of the blogs <paramref name="blogIds"/> and of the personal blogs of <paramref name="ownerAccountIds"/>,
    /// read at once for a whole page of a feed (ADR-0052). A blog that does not exist is left out; a missing personal
    /// blog is not created.
    /// </summary>
    Task<IReadOnlyList<BlogCard>> CardsAsync(
        IReadOnlyCollection<Guid> blogIds,
        IReadOnlyCollection<Guid> ownerAccountIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The cards of the personal blogs of <paramref name="accountIds"/> as a reader sees their authors, read at once for a
    /// whole tree of comments (#367, ADR-0054): without the blogs of frozen and erased accounts, whose profiles are closed
    /// (ADR-0180). An account without a personal blog is left out; the blog is not created.
    /// </summary>
    Task<IReadOnlyList<BlogCard>> AuthorCardsAsync(
        IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BlogCard>>([]);

    /// <summary>
    /// The addresses of those of <paramref name="blogIds"/> whose posts search engines may index (E17-02, ADR-0208), by id,
    /// read at once for a part of the sitemap: without the blogs of frozen and erased accounts (ADR-0180), the topics the
    /// administration hid (ADR-0176) and the blogs their owners closed to search engines (ADR-0228). A hidden profile is among them: its posts may be shown to everyone (ADR-0128).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, BlogAddress>> OpenAddressesAsync(
        IReadOnlyCollection<Guid> blogIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, BlogAddress>>(new Dictionary<Guid, BlogAddress>());

    /// <summary>
    /// The personal blogs whose nickname starts with <paramref name="query"/> (an <c>@</c> before it is ignored) or whose
    /// name contains it, in any case, for the admin panel's search of users (E15-11, ADR-0174): newest first, older than
    /// the blog <paramref name="before"/> when it is given, at most <paramref name="size"/>.
    /// </summary>
    Task<IReadOnlyList<BlogCard>> SearchPersonalAsync(
        string query, Guid? before, int size, CancellationToken cancellationToken);

    /// <summary>
    /// Those of <paramref name="accountIds"/> whose personal blog has <paramref name="query"/> in its name or nickname, in
    /// any case and as plain text (<c>%</c> and <c>_</c> match themselves), for a module that keeps only accounts, such as
    /// the search of one's own dialogs (E13-07, ADR-0202). Never anyone outside the given accounts; an erased account has no
    /// name left and never matches.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> MatchPeopleAsync(
        IReadOnlyCollection<Guid> accountIds, string query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<Guid>>([]);

    /// <summary>
    /// Those of <paramref name="channels"/> — outside channels linked to blogs (FR-TG-1) — whose authors hid the link to
    /// the original on the carried posts (FR-TG-5, ADR-0244), read at once for a whole page of posts. A channel no longer
    /// linked is not among them: its posts show the link again.
    /// </summary>
    Task<IReadOnlySet<string>> ChannelsHidingOriginalLinkAsync(
        IReadOnlyCollection<string> channels, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// The account of the person whose personal blog has <paramref name="nickname"/>, with or without <c>@</c> and in any
    /// case (E07-13, ADR-0232); <c>null</c> when there is none, or the account is frozen or erased.
    /// </summary>
    Task<Guid?> FindPersonByNicknameAsync(string? nickname, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(null);

    /// <summary>
    /// What guests do not see (E04-10, ADR-0128), from the shared cache: a cached feed page reads no database.
    /// </summary>
    Task<GuestPrivacy> GuestPrivacyAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The topics the administration hid (E15-12, ADR-0176), from the shared cache: their posts are out of every feed,
    /// for guests and signed-in readers alike.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> HiddenTopicsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<Guid>>([]);
}

/// <summary>What guests do not see (E04-10, ADR-0128).</summary>
/// <param name="HiddenBlogs">The hidden profiles: a guest gets neither their tabs nor their lists.</param>
/// <param name="AuthorsHiddenFromGuests">
/// The owners of hidden profiles with «показывать посты всем» off: a guest sees none of their posts.
/// </param>
public sealed record GuestPrivacy(IReadOnlyCollection<Guid> HiddenBlogs, IReadOnlyCollection<Guid> AuthorsHiddenFromGuests)
{
    /// <summary>The topics the administration hid (ADR-0176): hidden from everyone, kept here to share the cache.</summary>
    public IReadOnlyCollection<Guid> HiddenTopics { get; init; } = [];

    /// <summary>Nothing is hidden.</summary>
    public static GuestPrivacy None { get; } = new([], []);
}

/// <summary>What other modules' demo data may rely on (ADR-0009): the demo blogs the Blogs seeder writes.</summary>
public static class BlogsDemo
{
    /// <summary>
    /// The kind of the demo blogs' identifiers in <c>SeedData.Id</c>: the <c>n</c>-th demo blog is the personal blog
    /// of the <c>n</c>-th demo account.
    /// </summary>
    public const string BlogKind = "blog";

    /// <summary>The kind of the demo topics' identifiers in <c>SeedData.Id</c> (ADR-0046).</summary>
    public const string TopicKind = "topic";

    /// <summary>How many demo topics there are: <c>SeedData.Id(TopicKind, 0 .. TopicCount - 1)</c>.</summary>
    public const int TopicCount = 6;
}
