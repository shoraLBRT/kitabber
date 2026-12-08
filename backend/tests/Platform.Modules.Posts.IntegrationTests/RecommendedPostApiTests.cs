using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E14-06 (FR-SEARCH, ADR-0221): <c>GET /api/v1/recommendations</c> gives up to 20 posts by the reader's subscriptions and by
/// what the posts they opened have in common, then the popular ones, without what they read, hid or blocked and without
/// anything moderation keeps out of the feeds. Every post is by an author of its own unless a test says otherwise, and a
/// later one is hotter.
/// </summary>
public sealed class RecommendedPostApiTests(MyFeedApi api) : IClassFixture<MyFeedApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _reader;
    private Guid _author;
    private Subsite _authorBlog = null!;
    private Subsite _science = null!;
    private Subsite _cinema = null!;
    private Subsite _other = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _reader = Guid.CreateVersion7();
        _author = Guid.CreateVersion7();
        _authorBlog = Subsite.CreatePersonal(_author, now);
        _authorBlog.Rename("Анна");
        _science = Topic("Наука", "science");
        _cinema = Topic("Кино", "cinema");
        _other = Topic("Разное", "other");
        await api.SaveAsync<BlogsDbContext>(_authorBlog, _science, _cinema, _other);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ThePostsOfTheSubscriptionsComeFirstAndThePopularOnesFollow()
    {
        await FollowAsync(_science, _authorBlog);
        var both = await SaveAsync(_science.Id, _author);
        var inTopic = await SaveAsync(_science.Id);
        var byAuthor = await SaveAsync(_cinema.Id, _author);
        var popular = await SaveAsync(_other.Id, rating: 1000);

        using var response = await SendAsync(_reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal([both, byAuthor, inTopic, popular], Ids(body));
        Assert.True(body.GetProperty("personal").GetBoolean());
        // «Подписаться» of a row follows the blog or topic the post is in.
        Assert.Equal(
            [("Наука", true), ("Кино", false), ("Наука", true), ("Разное", false)],
            body.GetProperty("items").EnumerateArray().Select(i => (
                i.GetProperty("post").GetProperty("blog").GetProperty("name").GetString(),
                i.GetProperty("subscribed").GetBoolean())));
        Assert.Equal(
            "Анна",
            body.GetProperty("items")[0].GetProperty("post").GetProperty("author").GetProperty("name").GetString());
    }

    [Fact]
    public async Task WhatRepeatsInTheOpenedPostsRaisesAPostAndTheOpenedOnesAreLeftOut()
    {
        await OpenAsync(await SaveAsync(_science.Id, _author, "Про #космос"));
        await OpenAsync(await SaveAsync(_science.Id, _author, "Снова #космос"));
        await OpenAsync(await SaveAsync(_cinema.Id, text: "Про #театр"));
        var tagged = await SaveAsync(_other.Id, text: "И ещё #космос");
        var byAuthor = await SaveAsync(_authorBlog.Id, _author);
        var inTopic = await SaveAsync(_science.Id);
        var inTopicTagged = await SaveAsync(_science.Id, text: "Тоже #космос");
        // Opened once: the topic and the tag are no interest yet.
        var popular = await SaveAsync(_cinema.Id, text: "Тоже #театр", rating: 1000);

        Assert.Equal([inTopicTagged, inTopic, byAuthor, tagged, popular], await RecommendedAsync(_reader));
        // One reader's history is nobody else's: to another account the same posts are only popular.
        Assert.Equal(popular, (await RecommendedAsync(Guid.CreateVersion7()))[0]);
    }

    [Fact]
    public async Task AGuestAndANewAccountGetThePopularPosts()
    {
        var quiet = await SaveAsync(_science.Id);
        var loud = await SaveAsync(_cinema.Id, rating: 1000);
        var loudest = await SaveAsync(_other.Id, rating: 1_000_000);

        foreach (var reader in new Guid?[] { null, _reader })
        {
            using var response = await SendAsync(reader);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            Assert.Equal([loudest, loud, quiet], Ids(body));
            Assert.False(body.GetProperty("personal").GetBoolean());
            Assert.All(
                body.GetProperty("items").EnumerateArray(), i => Assert.False(i.GetProperty("subscribed").GetBoolean()));
        }
    }

    [Fact]
    public async Task HiddenPostsHiddenTopicsAndBlockedAuthorsAreLeftOutOfThePostsAndOfTheInterests()
    {
        await FollowAsync(_science, _cinema);
        var blocked = Guid.CreateVersion7();
        var shown = await SaveAsync(_science.Id);
        var hidden = await SaveAsync(_science.Id, rating: 1000);
        await SaveAsync(_science.Id, blocked, rating: 1000);
        await SaveAsync(_cinema.Id, rating: 1000);
        // The tag repeats only in the posts of the author the reader blocked later, so it raises nothing.
        await OpenAsync(await SaveAsync(_other.Id, blocked, "Про #театр"));
        await OpenAsync(await SaveAsync(_other.Id, blocked, "Снова #театр"));
        var tagged = await SaveAsync(_other.Id, text: "И ещё #театр");
        var popular = await SaveAsync(_other.Id);
        api.Exclusions.Set(_reader, new FeedExclusions([hidden], [_cinema.Id], [blocked]));

        Assert.Equal([shown, popular, tagged], await RecommendedAsync(_reader));
    }

    [Theory]
    [InlineData(ModerationMarks.AntispamHold)]
    [InlineData(SanctionKinds.LegalBlock)]
    [InlineData(SanctionKinds.FeedExclusion)]
    public async Task WhatModerationKeepsOutOfTheFeedsIsNotRecommended(string kind)
    {
        await FollowAsync(_science);
        var shown = await SaveAsync(_science.Id);
        var marked = await SaveAsync(_science.Id, rating: 1000);
        await ModerationMarks.PutAsync(api.Services, kind, marked, api.Time.GetUtcNow(), Ct);

        Assert.Equal([shown], await RecommendedAsync(_reader));
        Assert.Equal([shown], await RecommendedAsync(reader: null));
    }

    [Fact]
    public async Task DraftsDeletedPostsRepostsTheReadersOwnPostsAndHiddenTopicsAreNotRecommended()
    {
        var removed = Topic("Скрытая", "gone");
        removed.SetHiddenByAdmin(true);
        await api.SaveAsync<BlogsDbContext>(removed);
        await FollowAsync(_science, removed);
        var shown = await SaveAsync(_science.Id);
        await SaveAsync(_science.Id, change: p => p.Unpublish(p.PublishedAt!.Value));
        await SaveAsync(_science.Id, change: p => p.Delete(p.PublishedAt!.Value));
        await SaveAsync(_science.Id, _reader);
        await SaveAsync(removed.Id);
        await SaveRatedAsync(
            Post.CreateRepost(Guid.CreateVersion7(), _science.Id, shown, null, api.Time.GetUtcNow()), 1000);

        Assert.Equal([shown], await RecommendedAsync(_reader));
    }

    [Fact]
    public async Task AGuestIsNotGivenTheAuthorsWhoShowTheirPostsOnlyToSignedInReaders()
    {
        using var privacy = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/privacy")
        {
            Content = JsonContent.Create(new { hiddenProfile = true, showPostsToEveryone = false }),
        };
        privacy.As(_author.ToString("D"));
        (await _client.SendAsync(privacy, Ct)).EnsureSuccessStatusCode();
        var shown = await SaveAsync(_science.Id);
        var forSignedIn = await SaveAsync(_science.Id, _author);

        Assert.Equal([shown], await RecommendedAsync(reader: null));
        Assert.Equal([forSignedIn, shown], await RecommendedAsync(_reader));
    }

    [Fact]
    public async Task AFollowedPostOlderThanThirtyDaysComesOnlyAsAPopularOneAndTheTopicHasItsLimit()
    {
        await FollowAsync(_science);
        var old = await SaveAsync(_science.Id, rating: 10);
        api.Time.Advance(TimeSpan.FromDays(31));
        var popular = await SaveAsync(_other.Id);
        var fresh = await SaveAsync(_science.Id);
        Assert.Equal([fresh, popular, old], await RecommendedAsync(_reader));

        var more = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            more.Insert(0, await SaveAsync(_science.Id));
        }

        Assert.Equal([.. more, popular], await RecommendedAsync(_reader));
    }

    private Subsite Topic(string name, string nickname) =>
        Subsite.CreateTopic(name, nickname + _reader.ToString("N")[^8..], Guid.CreateVersion7(), api.Time.GetUtcNow());

    private Task FollowAsync(params Subsite[] blogs) => api.SaveAsync<BlogsDbContext>(
        [.. blogs.Select(b => (object)Subscription.Create(_reader, b.Id, api.Time.GetUtcNow()))]);

    private async Task<Guid> SaveAsync(
        Guid blog, Guid? author = null, string text = "Текст.", int rating = 0, Action<Post>? change = null)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(author ?? Guid.CreateVersion7(), blog, "Заголовок", PostFactory.Body(text), now);
        post.Publish(now);
        change?.Invoke(post);
        await SaveRatedAsync(post, rating);
        return post.Id;
    }

    private Task SaveRatedAsync(Post post, int rating) => api.SaveAsync<PostsDbContext>(
        post,
        PostHotness.Compute(
            post.Id, post.PublishedAt!.Value, new HotnessInputs(rating, 0, 0), HotnessCoefficients.Default, post.CreatedAt));

    private async Task OpenAsync(Guid post)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ViewedHistory>().RecordAsync(_reader, post, Ct);
    }

    private async Task<List<Guid>> RecommendedAsync(Guid? reader)
    {
        using var response = await SendAsync(reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Ids(await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private static List<Guid> Ids(JsonElement body) =>
        [.. body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

    private async Task<HttpResponseMessage> SendAsync(Guid? reader)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/recommendations");
        if (reader is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
