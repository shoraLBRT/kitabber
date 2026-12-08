using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E14-07: the widget «Интересные блоги» through <c>/api/v1/rating/blogs/interesting</c> (ADR-0233) — the month's rating
/// without the reader's own blog, the blogs they follow and the black lists both ways; the next places fill in; hidden
/// and frozen profiles leave; the candidates come from the cache for a minute; a guest's answer may be cached, a
/// person's never is.
/// </summary>
public sealed class InterestingBlogsApiTests(MyFeedApi api) : IClassFixture<MyFeedApi>, IAsyncLifetime
{
    private const string _path = "/api/v1/rating/blogs/interesting";

    private readonly List<Subsite> _blogs = [];
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Eight blogs: «Блог 1» is the first of the month, «Блог 8» the last.
    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        // The cache outlives the database of the test before.
        api.Time.Advance(InterestingBlogsCache.Lifetime);
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        for (var n = 1; n <= 8; n++)
        {
            var blog = Subsite.CreatePersonal(Guid.CreateVersion7(now.AddSeconds(n)), now);
            blog.Rename($"Блог {n}");
            _blogs.Add(blog);
        }

        await api.SaveAsync<BlogsDbContext>([.. _blogs]);
        await api.SaveAsync<PostsDbContext>([.. _blogs.Select((blog, at) => Row(blog, BlogRatingPeriods.Month, at + 1))]);
        // The week's rating has another first: the widget does not read it.
        await api.SaveAsync<PostsDbContext>(Row(_blogs[7], BlogRatingPeriods.Week, 1));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AGuestGetsTheFirstOfTheMonthAndTheAnswerMayBeCached()
    {
        using var response = await SendAsync(HttpMethod.Get, _path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.Public);
        Assert.Equal(InterestingBlogsCache.Lifetime, response.Headers.CacheControl.MaxAge);
        Assert.Contains("Authorization", response.Headers.Vary);
        var blogs = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("blogs");
        Assert.Equal(["Блог 1", "Блог 2", "Блог 3", "Блог 4", "Блог 5"], Names(blogs));
        Assert.Equal(_blogs[0].Id, blogs[0].GetProperty("id").GetGuid());
        Assert.Equal("personal", blogs[0].GetProperty("type").GetString());
        Assert.Equal(99, blogs[0].GetProperty("rating").GetInt64());
        Assert.False(blogs[0].TryGetProperty("ownerAccountId", out _));
    }

    [Fact]
    public async Task AReaderIsNotOfferedTheirOwnBlogNorTheOnesTheyFollowAndTheNextPlacesFillIn()
    {
        var reader = Owner(1);
        await FollowAsync(reader, 2, 3, 4, 5, 6);

        using var response = await SendAsync(HttpMethod.Get, $"{_path}?limit=2", reader);

        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.True(response.Headers.CacheControl.Private);
        Assert.Equal(["Блог 7", "Блог 8"], Names((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("blogs")));
    }

    [Fact]
    public async Task ASubscriptionMadeThroughTheApiTakesTheBlogOutAtOnceForThatReaderOnly()
    {
        var reader = Guid.CreateVersion7(api.Time.GetUtcNow());
        Assert.Equal("Блог 1", (await NamesAsync(reader))[0]);

        using (var subscribed = await SendAsync(HttpMethod.Put, $"/api/v1/blogs/{_blogs[0].Id}/subscription", reader))
        {
            Assert.Equal(HttpStatusCode.OK, subscribed.StatusCode);
        }

        Assert.Equal(["Блог 2", "Блог 3", "Блог 4", "Блог 5", "Блог 6"], await NamesAsync(reader));
        Assert.Equal("Блог 1", (await NamesAsync())[0]);
    }

    [Fact]
    public async Task TheBlackListsWorkBothWays()
    {
        var reader = Owner(8);
        await BlockAsync(reader, Owner(1));
        await BlockAsync(Owner(2), reader);
        await BlockAsync(Owner(3), Owner(4));

        Assert.Equal(["Блог 3", "Блог 4", "Блог 5", "Блог 6", "Блог 7"], await NamesAsync(reader));
    }

    [Fact]
    public async Task HiddenAndFrozenProfilesLeaveBeforeTheNextPassOfTheRating()
    {
        Assert.Equal("Блог 1", (await NamesAsync())[0]);
        await ChangeAsync(_blogs[1], b => b.Freeze(api.Time.GetUtcNow()));
        // Hidden through the API: it leaves at once, though the candidates are cached.
        using (var hidden = await SendAsync(
            HttpMethod.Put, "/api/v1/profiles/me/privacy", Owner(1), new { hiddenProfile = true, showPostsToEveryone = true }))
        {
            Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);
        }

        Assert.Equal("Блог 2", (await NamesAsync())[0]);
        api.Time.Advance(InterestingBlogsCache.Lifetime);
        Assert.Equal("Блог 3", (await NamesAsync())[0]);
        Assert.Equal("Блог 3", (await NamesAsync(Owner(8)))[0]);
    }

    [Fact]
    public async Task TheCandidatesAreGivenFromTheCacheForAMinute()
    {
        Assert.Equal("Блог 1", (await NamesAsync())[0]);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PostsDbContext>().BlogRatings.ExecuteDeleteAsync(Ct);
        }

        Assert.Equal("Блог 1", (await NamesAsync())[0]);
        api.Time.Advance(InterestingBlogsCache.Lifetime);
        Assert.Empty(await NamesAsync());
        Assert.Empty(await NamesAsync(Owner(1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(InterestingBlogs.MaxLimit + 1)]
    public async Task AWrongNumberIsRefused(int limit)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{_path}?limit={limit}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty("limit", out _));
    }

    private static BlogRatingRow Row(Subsite blog, string period, int place) => new()
    {
        Period = period,
        Place = place,
        AccountId = blog.OwnerAccountId!.Value,
        Rating = 100 - place,
        Posts = 1,
        ComputedAt = blog.CreatedAt,
    };

    private Guid Owner(int n) => _blogs[n - 1].OwnerAccountId!.Value;

    private Task FollowAsync(Guid reader, params int[] blogs) => api.SaveAsync<BlogsDbContext>(
        [.. blogs.Select(n => Subscription.Create(reader, _blogs[n - 1].Id, api.Time.GetUtcNow()))]);

    private async Task BlockAsync(Guid owner, Guid account)
    {
        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{account}", owner);
        Assert.True(response.IsSuccessStatusCode);
    }

    private async Task ChangeAsync(Subsite blog, Action<Subsite> change)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        change(await db.Subsites.SingleAsync(s => s.Id == blog.Id, Ct));
        await db.SaveChangesAsync(Ct);
    }

    private async Task<List<string>> NamesAsync(Guid? reader = null)
    {
        using var response = await SendAsync(HttpMethod.Get, _path, reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Names((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("blogs"));
    }

    private static List<string> Names(JsonElement blogs) =>
        [.. blogs.EnumerateArray().Select(b => b.GetProperty("name").GetString()!)];

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? reader = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (reader is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
