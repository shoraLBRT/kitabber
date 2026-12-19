using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Blogs.Profiles;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Blogs;

/// <summary><see cref="IBlogDirectory"/> over the schema <c>blogs</c> (ADR-0029).</summary>
internal sealed class BlogDirectory(
    BlogsDbContext db, PersonalBlogs personal, IMediaLibrary media, GuestPrivacyCache guestPrivacy) : IBlogDirectory
{
    /// <summary>The most blogs one search reads: a page of the panel and one more to tell there is a next.</summary>
    private const int _maxSearchPage = 101;

    public async Task<BlogSummary?> FindAsync(Guid blogId, CancellationToken cancellationToken) =>
        await db.Subsites.AsNoTracking().SingleOrDefaultAsync(s => s.Id == blogId, cancellationToken) is { } blog
            ? Summary(blog)
            : null;

    public async Task<IReadOnlySet<string>> ChannelsHidingOriginalLinkAsync(
        IReadOnlyCollection<string> channels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channels);
        if (channels.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var hidden = await db.Channels.AsNoTracking()
            .Where(c => channels.Contains(c.Channel) && !c.ShowsOriginalLink)
            .Select(c => c.Channel)
            .ToListAsync(cancellationToken);
        return hidden.ToHashSet(StringComparer.Ordinal);
    }

    public async Task<BlogSummary> EnsurePersonalBlogAsync(Guid accountId, CancellationToken cancellationToken) =>
        Summary(await personal.EnsureAsync(accountId, cancellationToken));

    public async Task<IReadOnlyList<BlogCard>> CardsAsync(
        IReadOnlyCollection<Guid> blogIds,
        IReadOnlyCollection<Guid> ownerAccountIds,
        CancellationToken cancellationToken)
    {
        if (blogIds.Count == 0 && ownerAccountIds.Count == 0)
        {
            return [];
        }

        var blogs = await db.Subsites.AsNoTracking()
            .Where(s => blogIds.Contains(s.Id)
                || (s.Type == SubsiteType.Personal && s.OwnerAccountId != null
                    && ownerAccountIds.Contains(s.OwnerAccountId.Value)))
            .ToListAsync(cancellationToken);
        return await CardsOfAsync(blogs, cancellationToken);
    }

    public async Task<IReadOnlyList<BlogCard>> AuthorCardsAsync(
        IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken)
    {
        if (accountIds.Count == 0)
        {
            return [];
        }

        var blogs = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Personal && s.OwnerAccountId != null
                && accountIds.Contains(s.OwnerAccountId.Value)
                && s.FrozenAt == null && s.ErasedAt == null)
            .ToListAsync(cancellationToken);
        return await CardsOfAsync(blogs, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, BlogAddress>> OpenAddressesAsync(
        IReadOnlyCollection<Guid> blogIds, CancellationToken cancellationToken) =>
        await db.Subsites.AsNoTracking()
            .Where(s => blogIds.Contains(s.Id) && !s.NoIndex && !s.HiddenByAdmin && s.FrozenAt == null && s.ErasedAt == null)
            .Select(s => new BlogAddress(s.Id, s.Type == SubsiteType.Personal ? "personal" : "topic", s.Nickname))
            .ToDictionaryAsync(a => a.Id, cancellationToken);

    public async Task<IReadOnlyList<BlogCard>> SearchPersonalAsync(
        string query, Guid? before, int size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var text = query.Trim().TrimStart('@').Trim();
        if (text.Length == 0)
        {
            return [];
        }

        var prefix = Topics.TopicCatalogRules.EscapeLike(text) + "%";
        var contains = Topics.TopicCatalogRules.ContainsPattern(text);
        var rows = db.Subsites.AsNoTracking().Where(s => s.Type == SubsiteType.Personal && s.OwnerAccountId != null
            && ((s.Nickname != null && EF.Functions.ILike(s.Nickname, prefix, @"\"))
                || (s.Name != null && EF.Functions.ILike(s.Name, contains, @"\"))));
        if (before is { } id)
        {
            rows = rows.Where(s => s.Id < id);
        }

        var blogs = await rows.OrderByDescending(s => s.Id)
            .Take(Math.Clamp(size, 1, _maxSearchPage))
            .ToListAsync(cancellationToken);
        return await CardsOfAsync(blogs, cancellationToken);
    }

    public async Task<IReadOnlyCollection<Guid>> MatchPeopleAsync(
        IReadOnlyCollection<Guid> accountIds, string query, CancellationToken cancellationToken)
    {
        if (accountIds.Count == 0)
        {
            return [];
        }

        var pattern = Topics.TopicCatalogRules.ContainsPattern(query);
        return await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Personal && s.OwnerAccountId != null
                && accountIds.Contains(s.OwnerAccountId.Value)
                && (EF.Functions.ILike(s.Name!, pattern, @"\") || EF.Functions.ILike(s.Nickname!, pattern, @"\")))
            .Select(s => s.OwnerAccountId!.Value)
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid?> FindPersonByNicknameAsync(string? nickname, CancellationToken cancellationToken) =>
        SubsiteRules.NormalizeNickname(nickname) is { } normalized
            ? await db.Subsites.AsNoTracking()
                .Where(s => s.Type == SubsiteType.Personal && s.Nickname == normalized
                    && s.FrozenAt == null && s.ErasedAt == null)
                .Select(s => s.OwnerAccountId)
                .SingleOrDefaultAsync(cancellationToken)
            : null;

    public Task<GuestPrivacy> GuestPrivacyAsync(CancellationToken cancellationToken) =>
        guestPrivacy.GetAsync(cancellationToken);

    public async Task<IReadOnlyCollection<Guid>> HiddenTopicsAsync(CancellationToken cancellationToken) =>
        (await guestPrivacy.GetAsync(cancellationToken)).HiddenTopics;

    private async Task<IReadOnlyList<BlogCard>> CardsOfAsync(List<Subsite> blogs, CancellationToken cancellationToken)
    {
        var avatarIds = blogs.Where(b => b.AvatarMediaId is not null).Select(b => b.AvatarMediaId!.Value).Distinct()
            .ToList();
        IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>> avatars = avatarIds.Count == 0
            ? new Dictionary<Guid, IReadOnlyList<ImageSource>>()
            : await media.ImageSourcesAsync(avatarIds, ProfileEndpoints.AvatarSourceVariants, cancellationToken);
        return
        [
            .. blogs.Select(blog => new BlogCard(
                blog.Id,
                Summary(blog).Kind,
                blog.OwnerAccountId,
                blog.Name,
                blog.Nickname,
                blog.AvatarMediaId is { } id && avatars.TryGetValue(id, out var sources) ? sources : [],
                blog.VerifiedAt is not null)),
        ];
    }

    private static BlogSummary Summary(Subsite blog) => new(
        blog.Id,
        blog.Type == SubsiteType.Personal ? BlogKind.Personal : BlogKind.Topic,
        blog.OwnerAccountId,
        blog.HiddenProfile,
        blog.PostsHiddenFromGuests,
        blog.CommentDefault,
        blog.HiddenByAdmin);
}
