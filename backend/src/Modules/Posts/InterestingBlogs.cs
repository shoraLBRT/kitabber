using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Posts;

/// <summary>A blog of the widget «Интересные блоги» (E14-07, ADR-0233).</summary>
/// <param name="Id">The blog.</param>
/// <param name="Type">Always <c>personal</c>: the widget offers people's blogs.</param>
/// <param name="Name">The name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
/// <param name="AvatarSources">The avatar for every screen density, narrowest first; empty without an avatar.</param>
/// <param name="Rating">What the author's posts of the last month gathered (ADR-0206).</param>
public sealed record InterestingBlogView(
    Guid Id, string Type, string? Name, string? Nickname, IReadOnlyList<ImageSource> AvatarSources, long Rating);

/// <summary>The widget «Интересные блоги»: the highest rated first.</summary>
/// <param name="Blogs">At most the asked number; for a signed-in reader, only the blogs they may subscribe to now.</param>
public sealed record InterestingBlogsView(IReadOnlyList<InterestingBlogView> Blogs);

/// <summary>A blog the widget may offer, as the cache keeps it: the row and the owner the reader's lists are checked by.</summary>
/// <param name="OwnerAccountId">The owner of the blog.</param>
/// <param name="Blog">The row of the widget.</param>
public sealed record InterestingBlogCandidate(Guid OwnerAccountId, InterestingBlogView Blog);

/// <summary>The rules of the widget «Интересные блоги» (E14-07, ADR-0233), with no database.</summary>
public static class InterestingBlogs
{
    /// <summary>How many blogs the widget shows when the reader asks for no number.</summary>
    public const int DefaultLimit = 5;

    /// <summary>The most blogs one read may ask for.</summary>
    public const int MaxLimit = 10;

    /// <summary>
    /// What one reader is offered of <paramref name="candidates"/>, in their order: not the blogs in
    /// <paramref name="leftOutBlogs"/> (hidden ones, those they follow), nor those of <paramref name="leftOutOwners"/>
    /// (the reader, the people they blocked and who blocked them), at most <paramref name="limit"/>.
    /// </summary>
    public static IReadOnlyList<InterestingBlogView> ForReader(
        IEnumerable<InterestingBlogCandidate> candidates,
        IReadOnlySet<Guid> leftOutBlogs,
        IReadOnlySet<Guid> leftOutOwners,
        int limit)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(leftOutBlogs);
        ArgumentNullException.ThrowIfNull(leftOutOwners);
        return
        [
            .. candidates
                .Where(c => !leftOutBlogs.Contains(c.Blog.Id) && !leftOutOwners.Contains(c.OwnerAccountId))
                .Select(c => c.Blog)
                .Take(limit),
        ];
    }
}

/// <summary>
/// <c>/api/v1/rating/blogs/interesting</c> (E14-07, spec.md section 5, ADR-0233): the widget «Интересные блоги» of the
/// desktop's right column — the first blogs of the month's rating (ADR-0206) the reader does not follow. Every place of
/// the rating is a candidate, so a reader who follows the first ones gets the next. The candidates are the same for
/// everyone and come from the cache (<see cref="InterestingBlogsCache"/>); the reader's own lists are applied after it.
/// </summary>
public sealed class InterestingBlogEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/rating").WithTags("Rating")
            .MapGet("/blogs/interesting", GetAsync)
            .Produces<InterestingBlogsView>()
            .ProducesValidationProblem()
            .WithName("GetInterestingBlogs")
            .WithSummary("The highest rated blogs of the month the reader is not subscribed to, for the right column");
    }

    private static async Task<IResult> GetAsync(
        [FromQuery] int? limit,
        ClaimsPrincipal user,
        HttpContext http,
        PostsDbContext db,
        InterestingBlogsCache cache,
        IBlogDirectory blogs,
        IBlogRatingRules rules,
        IBlogSubscriptions subscriptions,
        IBlockList blocks,
        CancellationToken ct)
    {
        if (limit is < 1 or > InterestingBlogs.MaxLimit)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["limit"] = [$"Число блогов — от 1 до {InterestingBlogs.MaxLimit}."],
            });
        }

        var candidates = await cache.GetOrReadAsync(token => ReadAsync(db, blogs, rules, token), ct);
        // A profile hidden since the candidates were cached leaves at once (ADR-0128).
        var leftOutBlogs = (await blogs.GuestPrivacyAsync(ct)).HiddenBlogs.ToHashSet();
        var leftOutOwners = new HashSet<Guid>();
        if (PostEndpoints.AccountOf(user) is { } reader)
        {
            // One person's answer: no cache keeps it.
            http.Response.Headers.CacheControl = "private, no-store";
            if (candidates.Count > 0)
            {
                leftOutBlogs.UnionWith(
                    await subscriptions.SubscribedAmongAsync(reader, [.. candidates.Select(c => c.Blog.Id)], ct));
                leftOutOwners.Add(reader);
                leftOutOwners.UnionWith(await blocks.BlockedByAsync(reader, ct));
                leftOutOwners.UnionWith(
                    await blocks.BlockersAmongAsync(reader, [.. candidates.Select(c => c.OwnerAccountId)], ct));
            }
        }
        else
        {
            http.Response.Headers.CacheControl = $"public, max-age={(int)InterestingBlogsCache.Lifetime.TotalSeconds}";
            http.Response.Headers.Append("Vary", "Authorization");
        }

        return TypedResults.Ok(new InterestingBlogsView(InterestingBlogs.ForReader(
            candidates, leftOutBlogs, leftOutOwners, limit ?? InterestingBlogs.DefaultLimit)));
    }

    // The places of the last pass without the profiles hidden, frozen or erased after it, with their cards.
    private static async Task<IReadOnlyList<InterestingBlogCandidate>> ReadAsync(
        PostsDbContext db, IBlogDirectory blogs, IBlogRatingRules rules, CancellationToken ct)
    {
        var places = await db.BlogRatings.AsNoTracking()
            .Where(r => r.Period == BlogRatingPeriods.Month)
            .OrderBy(r => r.Place)
            .Select(r => new { r.AccountId, r.Rating })
            .ToListAsync(ct);
        if (places.Count == 0)
        {
            return [];
        }

        var excluded = (await rules.ExclusionsAsync(ct)).Owners.ToHashSet();
        places.RemoveAll(p => excluded.Contains(p.AccountId));
        var cards = (await blogs.CardsAsync([], [.. places.Select(p => p.AccountId)], ct))
            .ToDictionary(c => c.OwnerAccountId!.Value);
        return
        [
            .. places.Where(p => cards.ContainsKey(p.AccountId)).Select(p =>
            {
                var card = cards[p.AccountId];
                return new InterestingBlogCandidate(
                    p.AccountId,
                    new InterestingBlogView(card.Id, "personal", card.Name, card.Nickname, card.AvatarSources, p.Rating));
            }),
        ];
    }
}

/// <summary>
/// The candidates of the widget «Интересные блоги» in the cache (E14-07, ADR-0233), as those of «Популярные комментарии»
/// (ADR-0105): read once, they are given from the cache until they are <see cref="Lifetime"/> old. The cache only speeds
/// the widget up: when it does not answer, the candidates are read from the database.
/// </summary>
public sealed partial class InterestingBlogsCache(
    IDistributedCache cache, TimeProvider time, ILogger<InterestingBlogsCache> logger)
{
    /// <summary>How long the candidates are given from the cache at most.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    /// <summary>The key of the cached candidates.</summary>
    public const string Key = "posts:interesting-blogs";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>The cached candidates, or <paramref name="read"/> from the database, which are then cached.</summary>
    public async Task<IReadOnlyList<InterestingBlogCandidate>> GetOrReadAsync(
        Func<CancellationToken, Task<IReadOnlyList<InterestingBlogCandidate>>> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        var answers = true;
        try
        {
            if (await cache.GetAsync(Key, ct) is { } bytes
                && JsonSerializer.Deserialize<Stored>(bytes, _json) is { } stored
                && stored.ExpiresAt > time.GetUtcNow())
            {
                return stored.Blogs;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
            answers = false;
        }

        var result = await read(ct);
        if (answers)
        {
            try
            {
                var entry = JsonSerializer.SerializeToUtf8Bytes(new Stored(time.GetUtcNow() + Lifetime, result), _json);
                await cache.SetAsync(
                    Key, entry, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime }, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogCacheFailed(logger, exception);
            }
        }

        return result;
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The cache of the interesting blogs did not answer; they are read from the database")]
    private static partial void LogCacheFailed(ILogger logger, Exception exception);

    private sealed record Stored(DateTimeOffset ExpiresAt, IReadOnlyList<InterestingBlogCandidate> Blogs);
}
