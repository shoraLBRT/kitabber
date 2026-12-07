using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-12 (FR-POST, ADR-0211): <c>GET /api/v1/posts/{id}/recommendations</c> gives 3 to 6 posts close to the post by
/// topic, tags and author, without those the reader opened or wrote and without anything kept out of the feeds.
/// </summary>
public sealed class PostRecommendationApiTests(MyFeedApi api) : IClassFixture<MyFeedApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _reader;
    private Guid _author;
    private Subsite _authorBlog = null!;
    private Subsite _topic = null!;
    private Subsite _otherTopic = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _reader = Guid.CreateVersion7();
        _author = Guid.CreateVersion7();
        var tag = _reader.ToString("N")[^8..];
        _authorBlog = Subsite.CreatePersonal(_author, now);
        _authorBlog.Rename("Анна");
        _topic = Subsite.CreateTopic("Наука", $"science{tag}", _author, now);
        _otherTopic = Subsite.CreateTopic("Кино", $"cinema{tag}", _author, now);
        await api.SaveAsync<BlogsDbContext>(_authorBlog, _topic, _otherTopic);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ThePostsOfTheTopicTheTagsAndTheAuthorAreRecommendedTheClosestFirst()
    {
        var post = await SaveAsync(_topic.Id, _author, "Текст #космос #луна");
        var byAuthor = await SaveAsync(_authorBlog.Id, _author);
        var inTopic = await SaveAsync(_topic.Id);
        var tagged = await SaveAsync(_otherTopic.Id, text: "Про #Космос и #луна");
        await SaveAsync(_otherTopic.Id, text: "Про #кино", rating: 1000);

        using var response = await SendAsync(post, _reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items");

        Assert.Equal([tagged, inTopic, byAuthor], Ids(items));
        var card = items[2];
        Assert.Equal("shown", card.GetProperty("state").GetString());
        Assert.Equal("Анна", card.GetProperty("author").GetProperty("name").GetString());
    }

    [Fact]
    public async Task AtMostSixAreGivenAndOpenedOnesMakeRoomForOthers()
    {
        var post = await SaveAsync(_topic.Id);
        var ids = new List<Guid>();
        for (var i = 0; i < 8; i++)
        {
            ids.Insert(0, await SaveAsync(_topic.Id));
        }

        Assert.Equal(ids.Take(6), await RecommendedAsync(post, _reader));
        await OpenAsync(ids[0], _reader);
        await OpenAsync(ids[2], _reader);

        // «Скрывать просмотренные» is off for the reader: the block leaves the opened posts out all the same.
        Assert.Equal([ids[1], .. ids.Skip(3)], await RecommendedAsync(post, _reader));
        // One reader's history touches neither another reader nor a guest.
        Assert.Equal(ids.Take(6), await RecommendedAsync(post, Guid.CreateVersion7()));
        Assert.Equal(ids.Take(6), await RecommendedAsync(post, reader: null));
    }

    [Fact]
    public async Task ThePopularPostsFillTheBlockUpToThreeAndFewerThanThreeAreNotGiven()
    {
        var post = await SaveAsync(_topic.Id);
        var close = await SaveAsync(_topic.Id);
        var popular = await SaveAsync(_otherTopic.Id, rating: 1000);
        Assert.Empty(await RecommendedAsync(post, _reader));

        var quiet = await SaveAsync(_otherTopic.Id, rating: 1);
        var loud = await SaveAsync(_otherTopic.Id, rating: 100);

        Assert.Equal([close, popular, loud], await RecommendedAsync(post, _reader));
        await OpenAsync(popular, _reader);
        Assert.Equal([close, loud, quiet], await RecommendedAsync(post, _reader));
    }

    [Fact]
    public async Task HiddenTopicsHiddenPostsAndBlockedAuthorsAreLeftOutOfTheCloseAndOfThePopular()
    {
        var post = await SaveAsync(_topic.Id, text: "Текст #космос");
        var shown = await SaveThreeAsync();
        var blocked = Guid.CreateVersion7();
        await SaveAsync(_topic.Id, blocked, "Про #космос", rating: 1000);
        var hidden = await SaveAsync(_topic.Id, text: "Про #космос", rating: 1000);
        await SaveAsync(_otherTopic.Id, text: "Про #космос", rating: 1000);
        api.Exclusions.Set(_reader, new FeedExclusions([hidden], [_otherTopic.Id], [blocked]));

        Assert.Equal(shown, await RecommendedAsync(post, _reader));
        Assert.Equal(6, (await RecommendedAsync(post, Guid.CreateVersion7())).Count);

        // With the post's own topic hidden nothing is close, and the popular ones are filtered the same way.
        api.Exclusions.Set(_reader, new FeedExclusions([hidden], [_otherTopic.Id, _topic.Id], [blocked]));
        Assert.Empty(await RecommendedAsync(post, _reader));
    }

    [Theory]
    [InlineData(ModerationMarks.AntispamHold)]
    [InlineData(SanctionKinds.LegalBlock)]
    [InlineData(SanctionKinds.FeedExclusion)]
    public async Task WhatModerationKeepsOutOfTheFeedsIsNotRecommended(string kind)
    {
        var post = await SaveAsync(_topic.Id);
        var shown = await SaveThreeAsync();
        var marked = await SaveAsync(_topic.Id, rating: 1000);
        await ModerationMarks.PutAsync(api.Services, kind, marked, api.Time.GetUtcNow(), Ct);

        Assert.Equal(shown, await RecommendedAsync(post, _reader));
        Assert.Equal(shown, await RecommendedAsync(post, reader: null));
    }

    [Fact]
    public async Task DraftsDeletedPostsRepostsAndTheReadersOwnPostsAreNotRecommended()
    {
        var post = await SaveAsync(_topic.Id);
        var shown = await SaveThreeAsync();
        await SaveAsync(_topic.Id, change: p => p.Unpublish(p.PublishedAt!.Value));
        await SaveAsync(_topic.Id, change: p => p.Delete(p.PublishedAt!.Value));
        await SaveAsync(_topic.Id, _reader);
        var now = api.Time.GetUtcNow();
        await SaveRatedAsync(Post.CreateRepost(Guid.CreateVersion7(), _topic.Id, post, null, now), 1000);
        await SaveRatedAsync(Post.CreateRepost(Guid.CreateVersion7(), _topic.Id, shown[0], null, now), 1000);

        Assert.Equal(shown, await RecommendedAsync(post, _reader));
    }

    [Fact]
    public async Task TheRepliesOfThePostAndThePostItAnswersAreAlreadyOnThePage()
    {
        var original = await SaveAsync(_topic.Id);
        var shown = await SaveThreeAsync();
        var reply = await SaveAsync(_topic.Id, change: p => p.ReplyTo(original));

        Assert.Equal(shown, await RecommendedAsync(original, _reader));
        Assert.Equal(shown, await RecommendedAsync(reply, _reader));
    }

    [Fact]
    public async Task TopicsHiddenByTheAdministrationAreLeftOutForEveryone()
    {
        var removed = Subsite.CreateTopic("Скрытая", $"gone{_reader.ToString("N")[^8..]}", _author, api.Time.GetUtcNow());
        removed.SetHiddenByAdmin(true);
        await api.SaveAsync<BlogsDbContext>(removed);
        var post = await SaveAsync(_topic.Id, text: "Текст #космос");
        var shown = await SaveThreeAsync();
        await SaveAsync(removed.Id, text: "Про #космос", rating: 1000);

        Assert.Equal(shown, await RecommendedAsync(post, _reader));
        Assert.Equal(shown, await RecommendedAsync(post, reader: null));
    }

    [Fact]
    public async Task AGuestIsNotGivenTheAuthorsWhoShowTheirPostsOnlyToSignedInReaders()
    {
        var secret = Guid.CreateVersion7();
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(secret, api.Time.GetUtcNow()));
        using var privacy = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/privacy")
        {
            Content = JsonContent.Create(new { hiddenProfile = true, showPostsToEveryone = false }),
        };
        privacy.As(secret.ToString("D"));
        (await _client.SendAsync(privacy, Ct)).EnsureSuccessStatusCode();
        var post = await SaveAsync(_topic.Id);
        var shown = await SaveThreeAsync();
        var forSignedIn = await SaveAsync(_topic.Id, secret);

        Assert.Equal(shown, await RecommendedAsync(post, reader: null));
        Assert.Equal([forSignedIn, .. shown], await RecommendedAsync(post, _reader));
    }

    [Fact]
    public async Task AMissingPostADraftAndARepostHaveNoRecommendations()
    {
        var original = await SaveAsync(_topic.Id);
        var draft = await SaveAsync(_topic.Id, change: p => p.Unpublish(p.PublishedAt!.Value));
        var repost = Post.CreateRepost(_author, _authorBlog.Id, original, null, api.Time.GetUtcNow());
        await SaveRatedAsync(repost, 0);

        foreach (var id in new[] { Guid.CreateVersion7(), draft, repost.Id })
        {
            using var response = await SendAsync(id, _reader);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(
                PostEndpoints.PostNotFoundCode,
                (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        }
    }

    /// <summary>Three posts of the topic by three authors, the newest (and so the hottest) first.</summary>
    private async Task<List<Guid>> SaveThreeAsync()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            ids.Insert(0, await SaveAsync(_topic.Id));
        }

        return ids;
    }

    private async Task<Guid> SaveAsync(
        Guid blog, Guid? author = null, string text = "Текст.", int rating = 0, Action<Post>? change = null)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(author ?? Guid.CreateVersion7(), blog, "Заголовок", PostFactory.Body(text), now);
        post.Publish(now);
        await SaveRatedAsync(post, rating);
        if (change is not null)
        {
            await ChangeAsync(post.Id, change);
        }

        return post.Id;
    }

    private async Task ChangeAsync(Guid id, Action<Post> change)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        change((await db.Posts.FindAsync([id], Ct))!);
        await db.SaveChangesAsync(Ct);
    }

    private Task SaveRatedAsync(Post post, int rating) => api.SaveAsync<PostsDbContext>(
        post,
        PostHotness.Compute(
            post.Id, post.PublishedAt!.Value, new HotnessInputs(rating, 0, 0), HotnessCoefficients.Default, post.CreatedAt));

    private async Task OpenAsync(Guid post, Guid reader)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ViewedHistory>().RecordAsync(reader, post, Ct);
    }

    private async Task<List<Guid>> RecommendedAsync(Guid post, Guid? reader)
    {
        using var response = await SendAsync(post, reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Ids((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items"));
    }

    private static List<Guid> Ids(JsonElement items) =>
        [.. items.EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];

    private async Task<HttpResponseMessage> SendAsync(Guid post, Guid? reader)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/posts/{post}/recommendations");
        if (reader is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
