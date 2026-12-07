using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E14-04: a pass of the rating of blogs and <c>/api/v1/rating/blogs</c> (ADR-0206): the places by the posts of the
/// period and the places before, what does not count, the reader's marks and black list, the pages and the refusals.
/// The schedule is tested by <see cref="BlogRatingWorkersTests"/>.
/// </summary>
public sealed class BlogRatingApiTests(MyFeedApi api) : IClassFixture<MyFeedApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Subsite _anna = null!;
    private Subsite _boris = null!;
    private Subsite _vera = null!;
    private Subsite _topic = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _anna = Personal(now, "Анна");
        _boris = Personal(now.AddSeconds(1), "Борис");
        _vera = Personal(now.AddSeconds(2), "Вера");
        _topic = Subsite.CreateTopic("Наука", "science", Guid.CreateVersion7(now), now);
        await api.SaveAsync<BlogsDbContext>(_anna, _boris, _vera, _topic);
        // Two months on, so every test has the period before to fill.
        api.Time.Advance(TimeSpan.FromDays(60));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PlacesFollowTheRatingOfThePeriodAndShowThePlaceBefore()
    {
        // The week before: Анна 10, Борис 5. This week: Борис 4 + 5 (one post in a topic), Анна 6, Вера 2.
        await PostAsync(_anna, 10, daysAgo: 9);
        await PostAsync(_boris, 5, daysAgo: 8);
        await PostAsync(_boris, 4, daysAgo: 2);
        await PostAsync(_boris, 5, daysAgo: 1, blog: _topic);
        await PostAsync(_anna, 6, daysAgo: 3);
        await PostAsync(_vera, 2, daysAgo: 1);

        await RunAsync();

        Assert.Equal(
            [("Борис", 1, 2, 9, 2), ("Анна", 2, 1, 6, 1), ("Вера", 3, null, 2, 1)],
            Rows(await GetAsync("?period=week")));
        // The month holds both weeks and had nothing before it; it is the default.
        Assert.Equal(
            [("Анна", 1, null, 16, 2), ("Борис", 2, null, 14, 3), ("Вера", 3, null, 2, 1)],
            Rows(await GetAsync(string.Empty)));
    }

    [Fact]
    public async Task TheNextPassReplacesThePlaces()
    {
        await PostAsync(_anna, 3, daysAgo: 1);
        await RunAsync();
        Assert.Equal(["Анна"], Names(await GetAsync("?period=week")));

        await PostAsync(_boris, 8, daysAgo: 1);
        Assert.Equal(["Анна"], Names(await GetAsync("?period=week")));
        await RunAsync();
        Assert.Equal(["Борис", "Анна"], Names(await GetAsync("?period=week")));

        // Without new posts the week empties and the places go to the period before.
        api.Time.Advance(TimeSpan.FromDays(7));
        await PostAsync(_anna, 1, daysAgo: 0);
        await RunAsync();
        Assert.Equal([("Анна", 1, 2, 1, 1)], Rows(await GetAsync("?period=week")));
    }

    [Fact]
    public async Task RepostsHeldDeletedAndUnratedPostsAndHiddenTopicsDoNotCount()
    {
        var original = await PostAsync(_anna, 1, daysAgo: 2);
        var now = api.Time.GetUtcNow();
        await SaveRatedAsync(Post.CreateRepost(_boris.OwnerAccountId!.Value, _boris.Id, original, null, now), 50);
        await PostAsync(_boris, 50, daysAgo: 1, change: p => p.Hold(now));
        await PostAsync(_boris, 50, daysAgo: 1, change: p => p.Delete(now));
        await PostAsync(_boris, 0, daysAgo: 1);
        await PostAsync(_boris, 50, daysAgo: 1, blog: _topic);
        await ChangeAsync(_topic, t => t.SetHiddenByAdmin(true));

        await RunAsync();

        Assert.Equal(["Анна"], Names(await GetAsync("?period=week")));
    }

    [Theory]
    [InlineData(ModerationMarks.AntispamHold)]
    [InlineData(SanctionKinds.LegalBlock)]
    [InlineData(SanctionKinds.FeedExclusion)]
    public async Task APostModerationKeepsOutOfTheFeedsCountsInNeitherPeriodUntilItIsBack(string kind)
    {
        var before = await PostAsync(_anna, 10, daysAgo: 9);
        await PostAsync(_boris, 5, daysAgo: 8);
        var current = await PostAsync(_anna, 20, daysAgo: 2);
        await PostAsync(_anna, 6, daysAgo: 1);
        await PostAsync(_boris, 9, daysAgo: 1);
        await ModerationMarks.PutAsync(api.Services, kind, before, api.Time.GetUtcNow(), Ct);
        await ModerationMarks.PutAsync(api.Services, kind, current, api.Time.GetUtcNow(), Ct);

        await RunAsync();
        Assert.Equal([("Борис", 1, 1, 9, 1), ("Анна", 2, null, 6, 1)], Rows(await GetAsync("?period=week")));

        await ModerationMarks.LiftAllAsync(api.Services, api.Time.GetUtcNow(), Ct);
        await RunAsync();
        Assert.Equal([("Анна", 1, 1, 26, 2), ("Борис", 2, 2, 9, 1)], Rows(await GetAsync("?period=week")));
    }

    [Fact]
    public async Task HiddenAndFrozenBlogsTakeNoPlaces()
    {
        await PostAsync(_anna, 30, daysAgo: 1);
        await PostAsync(_boris, 20, daysAgo: 1);
        await PostAsync(_vera, 10, daysAgo: 1);
        await ChangeAsync(_anna, b => b.SetPrivacy(hiddenProfile: true, showPostsToEveryone: true));
        await ChangeAsync(_boris, b => b.Freeze(api.Time.GetUtcNow()));

        await RunAsync();

        Assert.Equal([("Вера", 1, null, 10, 1)], Rows(await GetAsync("?period=week")));
    }

    [Fact]
    public async Task ABlogHiddenAfterThePassLeavesAtOnce()
    {
        await PostAsync(_anna, 30, daysAgo: 1);
        await PostAsync(_boris, 20, daysAgo: 1);
        await RunAsync();

        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/privacy")
        {
            Content = JsonContent.Create(new { hiddenProfile = true, showPostsToEveryone = true }),
        };
        request.As(_anna.OwnerAccountId!.Value.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal([("Борис", 2, null, 20, 1)], Rows(await GetAsync("?period=week")));
    }

    [Fact]
    public async Task AReaderSeesTheirSubscriptionsAndNotTheBlogsTheyBlocked()
    {
        await PostAsync(_anna, 30, daysAgo: 1);
        await PostAsync(_boris, 20, daysAgo: 1);
        await PostAsync(_vera, 10, daysAgo: 1);
        await RunAsync();
        var reader = _vera.OwnerAccountId!.Value;
        await api.SaveAsync<BlogsDbContext>(Subscription.Create(reader, _boris.Id, api.Time.GetUtcNow()));
        api.Exclusions.Set(reader, new FeedExclusions([], [], [_anna.OwnerAccountId!.Value]));

        var mine = await GetAsync("?period=week", reader);

        Assert.Equal(
            [("Борис", 2, true, false), ("Вера", 3, false, true)],
            mine.GetProperty("items").EnumerateArray().Select(i => (
                i.GetProperty("name").GetString()!,
                i.GetProperty("place").GetInt32(),
                i.GetProperty("subscribed").GetBoolean(),
                i.GetProperty("own").GetBoolean())));
        var guests = await GetAsync("?period=week");
        Assert.Equal(["Анна", "Борис", "Вера"], Names(guests));
        Assert.All(guests.GetProperty("items").EnumerateArray(), i => Assert.False(
            i.GetProperty("subscribed").GetBoolean() || i.GetProperty("own").GetBoolean()));
    }

    [Fact]
    public async Task PagesFollowEachOther()
    {
        await PostAsync(_anna, 30, daysAgo: 1);
        await PostAsync(_boris, 20, daysAgo: 1);
        await PostAsync(_vera, 10, daysAgo: 1);
        await RunAsync();

        var first = await GetAsync("?period=week&limit=2");
        var cursor = Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!);
        var second = await GetAsync($"?period=week&limit=2&cursor={cursor}");

        Assert.Equal(["Анна", "Борис"], Names(first));
        Assert.Equal(["Вера"], Names(second));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task WithoutRatedPostsTheRatingIsEmpty()
    {
        await RunAsync();

        Assert.Empty(Names(await GetAsync(string.Empty)));
    }

    [Theory]
    [InlineData("period=day")]
    [InlineData("period=WEEK")]
    [InlineData("limit=0")]
    [InlineData("cursor=not-a-cursor")]
    public async Task AnInvalidRequestIsRefused(string query)
    {
        using var response = await _client.GetAsync($"/api/v1/rating/blogs?{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task APassWhileAnotherRunsDoesNothing()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({BlogRatingCalculator.LockKey})", Ct);

        Assert.False(await PassAsync());
    }

    private static Subsite Personal(DateTimeOffset now, string name)
    {
        var blog = Subsite.CreatePersonal(Guid.CreateVersion7(now), now);
        blog.Rename(name);
        return blog;
    }

    // A published post with its rating as the hotness pass stores it (ADR-0086).
    private async Task<Guid> PostAsync(
        Subsite author, int rating, int daysAgo, Subsite? blog = null, Action<Post>? change = null)
    {
        var at = api.Time.GetUtcNow().AddDays(-daysAgo);
        var post = Post.CreateDraft(
            author.OwnerAccountId!.Value, (blog ?? author).Id, "Заголовок", PostFactory.Body("Текст."), at);
        post.Publish(at);
        change?.Invoke(post);
        await SaveRatedAsync(post, rating);
        return post.Id;
    }

    private Task SaveRatedAsync(Post post, int rating) => api.SaveAsync<PostsDbContext>(
        post,
        PostHotness.Compute(
            post.Id, post.PublishedAt!.Value, new HotnessInputs(rating, 0, 0), HotnessCoefficients.Default, post.CreatedAt));

    private async Task ChangeAsync(Subsite blog, Action<Subsite> change)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        change(await db.Subsites.SingleAsync(s => s.Id == blog.Id, Ct));
        await db.SaveChangesAsync(Ct);
    }

    private async Task RunAsync() => Assert.True(await PassAsync());

    // The calculator is registered in the workers host; here it runs over the API host's services.
    private async Task<bool> PassAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await ActivatorUtilities.CreateInstance<BlogRatingCalculator>(scope.ServiceProvider).RunAsync(Ct);
    }

    private async Task<JsonElement> GetAsync(string query, Guid? reader = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/rating/blogs{query}");
        if (reader is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static List<string> Names(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!)];

    private static List<(string Name, int Place, int? Previous, long Rating, int Posts)> Rows(JsonElement page) =>
    [
        .. page.GetProperty("items").EnumerateArray().Select(i => (
            i.GetProperty("name").GetString()!,
            i.GetProperty("place").GetInt32(),
            i.GetProperty("previousPlace") is { ValueKind: JsonValueKind.Number } before ? before.GetInt32() : (int?)null,
            i.GetProperty("rating").GetInt64(),
            i.GetProperty("posts").GetInt32())),
    ];
}
