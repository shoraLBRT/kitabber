using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Moderation.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E14-05 (FR-SEARCH, ADR-0220): <c>/api/v1/topics/catalog?order=activity</c>, the topics of the section «Рейтинг» by the
/// posts of the last 30 days: what counts and what does not, the pages, the search, the reader's subscriptions and how
/// long the numbers are kept. The order by subscribers is tested by <c>TopicCatalogApiTests</c> of the Blogs module.
/// </summary>
public sealed class TopicActivityApiTests(MyFeedApi api) : IClassFixture<MyFeedApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Subsite _quiet = null!;
    private Subsite _science = null!;
    private Subsite _games = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = Guid.CreateVersion7(api.Time.GetUtcNow());
        _quiet = await TopicAsync("Тихая", "quiet", followers: 2);
        _science = await TopicAsync("Наука", "science", followers: 1);
        _games = await TopicAsync("Игры", "games", followers: 0);
        api.Time.Advance(TimeSpan.FromDays(60));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TopicsAreSortedByThePostsOfTheLastThirtyDays()
    {
        await PostAsync(_science, daysAgo: 1);
        await PostAsync(_games, daysAgo: 0);
        await PostAsync(_games, daysAgo: 29);
        await PostAsync(_quiet, daysAgo: 31);
        await PostAsync(_quiet, daysAgo: 40);
        await PostAsync(_quiet, daysAgo: 50);

        Assert.Equal([("Игры", 2), ("Наука", 1), ("Тихая", 0)], Rows(await GetAsync("?order=activity")));
        // By subscribers the order is another, and it is the default; the activity is shown there too.
        (string, int)[] followed = [("Тихая", 0), ("Наука", 1), ("Игры", 2)];
        Assert.Equal(followed, Rows(await GetAsync("?order=subscribers")));
        Assert.Equal(followed, Rows(await GetAsync(string.Empty)));
    }

    [Fact]
    public async Task DraftsDeletedPostsRepostsAndTheAuthorsHiddenFromGuestsDoNotCount()
    {
        var now = api.Time.GetUtcNow();
        var original = await PostAsync(_science, daysAgo: 1);
        await PostAsync(_games, daysAgo: 1, change: p => p.Delete(now));
        await PostAsync(_games, daysAgo: 1, change: p => p.Hold(now));
        await api.SaveAsync<PostsDbContext>(
            Draft(_games, now),
            Post.CreateRepost(_author, _games.Id, original, null, now));
        var hidden = Subsite.CreatePersonal(Guid.CreateVersion7(now), now);
        hidden.SetPrivacy(hiddenProfile: true, showPostsToEveryone: false);
        await api.SaveAsync<BlogsDbContext>(hidden);
        await PostAsync(_games, daysAgo: 1, author: hidden.OwnerAccountId);

        Assert.Equal([("Наука", 1), ("Игры", 0), ("Тихая", 0)], Rows(await GetAsync("?order=activity")));
    }

    [Theory]
    [InlineData(ModerationMarks.AntispamHold)]
    [InlineData(SanctionKinds.LegalBlock)]
    [InlineData(SanctionKinds.FeedExclusion)]
    public async Task APostModerationKeepsOutOfTheFeedsDoesNotCountUntilItIsBack(string kind)
    {
        await PostAsync(_science, daysAgo: 1);
        Guid[] kept = [await PostAsync(_games, daysAgo: 1), await PostAsync(_games, daysAgo: 2)];
        foreach (var post in kept)
        {
            await ModerationMarks.PutAsync(api.Services, kind, post, api.Time.GetUtcNow(), Ct);
        }

        Assert.Equal([("Наука", 1), ("Игры", 0), ("Тихая", 0)], Rows(await GetAsync("?order=activity")));

        await ModerationMarks.LiftAllAsync(api.Services, api.Time.GetUtcNow(), Ct);
        api.Time.Advance(TopicActivityCache.Lifetime);
        Assert.Equal([("Игры", 2), ("Наука", 1), ("Тихая", 0)], Rows(await GetAsync("?order=activity")));
    }

    [Fact]
    public async Task ATopicTheAdministrationHidLeavesAtOnce()
    {
        await PostAsync(_games, daysAgo: 1);
        Assert.Equal(["Игры", "Наука", "Тихая"], Names(await GetAsync("?order=activity")));

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            (await db.Subsites.SingleAsync(s => s.Id == _games.Id, Ct)).SetHiddenByAdmin(true);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(["Наука", "Тихая"], Names(await GetAsync("?order=activity")));
        Assert.Equal(["Тихая", "Наука"], Names(await GetAsync("?order=subscribers")));
    }

    [Fact]
    public async Task PagesReadOneAfterAnotherGoByTheSameNumbers()
    {
        await PostAsync(_science, daysAgo: 1);
        await PostAsync(_games, daysAgo: 1);
        await PostAsync(_games, daysAgo: 1);

        var seen = new List<string>();
        var page = await GetAsync("?order=activity&limit=1");
        seen.AddRange(Names(page));
        // The last topic becomes the liveliest between the pages: with live numbers it would be lost.
        for (var i = 0; i < 5; i++)
        {
            await PostAsync(_quiet, daysAgo: 0);
        }

        while (page.GetProperty("nextCursor").GetString() is { } cursor)
        {
            page = await GetAsync($"?order=activity&limit=1&cursor={Uri.EscapeDataString(cursor)}");
            seen.AddRange(Names(page));
        }

        Assert.Equal(["Игры", "Наука", "Тихая"], seen);
        api.Time.Advance(TopicActivityCache.Lifetime);
        Assert.Equal([("Тихая", 5), ("Игры", 2), ("Наука", 1)], Rows(await GetAsync("?order=activity")));
    }

    [Fact]
    public async Task TheSearchKeepsTheOrder()
    {
        var popular = await TopicAsync("Научпоп", "popsci", followers: 0);
        await PostAsync(_science, daysAgo: 1);
        await PostAsync(popular, daysAgo: 1);
        await PostAsync(popular, daysAgo: 1);
        await PostAsync(_games, daysAgo: 1);

        Assert.Equal(["Научпоп", "Наука"], Names(await GetAsync("?order=activity&q=" + Uri.EscapeDataString("нау"))));
    }

    [Theory]
    [InlineData("activity")]
    [InlineData("subscribers")]
    public async Task AReaderSeesTheirSubscriptionsAndAGuestNone(string order)
    {
        var reader = Guid.CreateVersion7(api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(Subscription.Create(reader, _science.Id, api.Time.GetUtcNow()));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/topics/catalog?order={order}");
        request.As(reader.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);

        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal(["Наука"], Subscribed(await response.Content.ReadFromJsonAsync<JsonElement>(Ct)));
        Assert.Empty(Subscribed(await GetAsync($"?order={order}")));
    }

    [Theory]
    [InlineData("order=rating", "order")]
    [InlineData("order=ACTIVITY", "order")]
    [InlineData("order=activity&limit=0", null)]
    [InlineData("order=activity&cursor=broken", null)]
    public async Task AnInvalidRequestIsRefused(string query, string? field)
    {
        using var response = await _client.GetAsync($"/api/v1/topics/catalog?{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (field is not null)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
        }
    }

    private async Task<Subsite> TopicAsync(string name, string nickname, int followers)
    {
        var now = api.Time.GetUtcNow();
        var topic = Subsite.CreateTopic(name, nickname, _author, now);
        await api.SaveAsync<BlogsDbContext>(
            [topic, .. Enumerable.Range(0, followers).Select(_ => Subscription.Create(Guid.CreateVersion7(now), topic.Id, now))]);
        // Each topic is newer than the one before, so equal numbers keep a known order.
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return topic;
    }

    private Post Draft(Subsite topic, DateTimeOffset at, Guid? author = null) =>
        Post.CreateDraft(author ?? _author, topic.Id, "Заголовок", PostFactory.Body("Текст."), at);

    private async Task<Guid> PostAsync(Subsite topic, int daysAgo, Guid? author = null, Action<Post>? change = null)
    {
        var at = api.Time.GetUtcNow().AddDays(-daysAgo);
        var post = Draft(topic, at, author);
        post.Publish(at);
        change?.Invoke(post);
        await api.SaveAsync<PostsDbContext>(post);
        return post.Id;
    }

    private async Task<JsonElement> GetAsync(string query)
    {
        using var response = await _client.GetAsync($"/api/v1/topics/catalog{query}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static JsonElement[] Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    private static List<string> Names(JsonElement page) => [.. Items(page).Select(i => i.GetProperty("name").GetString()!)];

    private static List<(string Name, int Posts)> Rows(JsonElement page) =>
        [.. Items(page).Select(i => (i.GetProperty("name").GetString()!, i.GetProperty("recentPostCount").GetInt32()))];

    private static List<string> Subscribed(JsonElement page) =>
        [.. Items(page).Where(i => i.GetProperty("subscribed").GetBoolean()).Select(i => i.GetProperty("name").GetString()!)];
}
