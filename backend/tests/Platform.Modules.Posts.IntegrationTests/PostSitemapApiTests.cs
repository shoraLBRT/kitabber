using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>What moderation keeps from guests: a blocked or held post, as the Moderation module names it.</summary>
public sealed class FakeGuestExclusions : IFeedExclusionSource
{
    public IReadOnlyCollection<Guid> Posts { get; set; } = [];

    public Task<FeedExclusions> ForReaderAsync(Guid accountId, CancellationToken cancellationToken) =>
        Task.FromResult(FeedExclusions.None);

    public Task<FeedExclusions> ForGuestAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new FeedExclusions(Posts, [], []));
}

public sealed class SitemapApi : IntegrationApiFactory
{
    public SitemapApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services =>
        {
            services.AddTestAuthentication();
            services.AddSingleton<FakeGuestExclusions>();
            services.AddSingleton<IFeedExclusionSource>(sp => sp.GetRequiredService<FakeGuestExclusions>());
        });

    public FakeGuestExclusions Exclusions => Services.GetRequiredService<FakeGuestExclusions>();
}

/// <summary>
/// E17-02 (spec.md §6, ADR-0208): the sitemap of posts is cut by months and parts and follows the posts, and it holds only
/// what a guest may read and a search engine may index.
/// </summary>
public sealed class PostSitemapApiTests(SitemapApi api) : IClassFixture<SitemapApi>, IAsyncLifetime
{
    private const string _index = "/api/v1/sitemap/posts";

    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Exclusions.Posts = [];
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PostsComeByTheMonthOfPublicationWithWhatTheirAddressIsBuiltFrom()
    {
        var topic = Subsite.CreateTopic("Книги", "books", Guid.CreateVersion7(), api.Time.GetUtcNow());
        var october = Published(topic, new(2026, 10, 31, 23, 59, 59, TimeSpan.Zero), "Привет, мир");
        var november = Published(topic, new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), title: null);
        await api.SaveAsync<BlogsDbContext>(topic);
        await api.SaveAsync<PostsDbContext>(october, november);

        Assert.Equal(
            [new("2026-10", 1, october.PublishedAt!.Value), new("2026-11", 1, november.PublishedAt!.Value)],
            await IndexAsync());
        var first = Assert.Single(await PartAsync("2026-10", 1));
        Assert.Equal((october.Id, "privet-mir", october.PublishedAt), (first.Id, first.Slug, first.ModifiedAt));
        Assert.Equal((topic.Id, "topic", "books"), (first.Blog.Id, first.Blog.Type, first.Blog.Nickname));
        Assert.Null(Assert.Single(await PartAsync("2026-11", 1)).Slug);
    }

    [Fact]
    public async Task AMonthWithMorePostsThanAPartHoldsIsSplit()
    {
        var at = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);
        var topic = Subsite.CreateTopic("Книги", "books", Guid.CreateVersion7(), at);
        var first = Published(topic, at, "Первый");
        await api.SaveAsync<BlogsDbContext>(topic);
        await api.SaveAsync<PostsDbContext>(first);
        await CopyAsync(first.Id, PostSitemapEndpoints.PartSize);

        Assert.Equal([("2026-11", 1), ("2026-11", 2)], (await IndexAsync()).Select(p => (p.Month, p.Number)));
        var one = await PartAsync("2026-11", 1);
        var two = await PartAsync("2026-11", 2);
        Assert.Equal(PostSitemapEndpoints.PartSize, one.Count);
        Assert.Equal(first.Id, one[0].Id);
        Assert.DoesNotContain(Assert.Single(two).Id, one.Select(p => p.Id));
    }

    [Fact]
    public async Task ANewPostAndAnEditAreInThePartAtOnceAndInTheIndexAfterItsLifetime()
    {
        var now = api.Time.GetUtcNow();
        var topic = Subsite.CreateTopic("Книги", "books", Guid.CreateVersion7(), now);
        var post = Published(topic, now, "Старое имя");
        await api.SaveAsync<BlogsDbContext>(topic);
        Assert.Empty(await IndexAsync());

        await api.SaveAsync<PostsDbContext>(post);
        Assert.Equal("staroe-imya", Assert.Single(await PartAsync(Month(now), 1)).Slug);
        Assert.Empty(await IndexAsync());
        api.Time.Advance(PostSitemapEndpoints.Lifetime);
        Assert.Equal(now, Assert.Single(await IndexAsync()).ModifiedAt);

        var edited = api.Time.GetUtcNow();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            (await db.Posts.SingleAsync(p => p.Id == post.Id, Ct)).Edit(topic.Id, "Новое имя", PostFactory.Body("Текст."), edited);
            await db.SaveChangesAsync(Ct);
        }

        var entry = Assert.Single(await PartAsync(Month(now), 1));
        Assert.Equal(("novoe-imya", edited), (entry.Slug, entry.ModifiedAt));
        api.Time.Advance(PostSitemapEndpoints.Lifetime);
        Assert.Equal(edited, Assert.Single(await IndexAsync()).ModifiedAt);
    }

    [Fact]
    public async Task OnlyWhatAGuestMayReadIsListed()
    {
        var now = api.Time.GetUtcNow();
        Subsite Personal(Action<Subsite>? change = null)
        {
            var blog = Subsite.CreatePersonal(Guid.CreateVersion7(), now);
            change?.Invoke(blog);
            return blog;
        }

        var open = Personal();
        var shownByHidden = Personal(b => b.SetPrivacy(hiddenProfile: true, showPostsToEveryone: true));
        var hidden = Personal(b => b.SetPrivacy(hiddenProfile: true, showPostsToEveryone: false));
        var frozen = Personal(b => b.Freeze(now));
        var erased = Personal(b => b.Erase(now));
        var hiddenTopic = Subsite.CreateTopic("Скрытая", "concealed", Guid.CreateVersion7(), now);
        hiddenTopic.SetHiddenByAdmin(true);
        var topic = Subsite.CreateTopic("Книги", "books", Guid.CreateVersion7(), now);
        await api.SaveAsync<BlogsDbContext>(open, shownByHidden, hidden, frozen, erased, hiddenTopic, topic);

        var listed = Published(open, now, "Открытый");
        var listedToo = Published(shownByHidden, now, "Показан всем");
        var held = Published(open, now, "На проверке");
        var deleted = Published(open, now, "Удалён");
        deleted.Delete(now);
        var unpublished = Published(open, now, "Снят");
        unpublished.Unpublish(now);
        var draft = Post.CreateDraft(open.OwnerAccountId!.Value, open.Id, "Черновик", PostFactory.Body("Текст."), now);
        var byHiddenInTopic = Published(topic, now, "Автор скрыт", hidden.OwnerAccountId);
        var repost = Post.CreateRepost(topic.OwnerAccountId!.Value, open.Id, listed.Id, null, now);
        await api.SaveAsync<PostsDbContext>(
            listed, listedToo, held, deleted, unpublished, draft, byHiddenInTopic, repost,
            Published(hidden, now, "Скрыт"), Published(frozen, now, "Заморожен"), Published(erased, now, "Стёрт"),
            Published(hiddenTopic, now, "Скрытая тема"));
        api.Exclusions.Posts = [held.Id];

        Assert.Equal(
            new[] { listed.Id, listedToo.Id }.Order(), (await PartAsync(Month(now), 1)).Select(p => p.Id).Order());

        // The answer is for search engines: a signed-in reader gets no more.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_index}/{Month(now)}/1");
        request.As(hidden.OwnerAccountId!.Value.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<List<SitemapPostView>>(Ct))!.Count);
    }

    // #586 (ADR-0228): a closed post, and every post of a closed blog, whoever wrote the others.
    [Fact]
    public async Task WhatItsAuthorClosedToSearchEnginesIsLeftOutAndComesBackWhenOpened()
    {
        var now = api.Time.GetUtcNow();
        var open = Subsite.CreatePersonal(Guid.CreateVersion7(), now);
        var closed = Subsite.CreatePersonal(Guid.CreateVersion7(), now);
        var topic = Subsite.CreateTopic("Книги", "books", Guid.CreateVersion7(), now);
        await api.SaveAsync<BlogsDbContext>(open, closed, topic);
        var listed = Published(open, now, "Открытый");
        var closedPost = Published(open, now, "Закрытый");
        closedPost.Configure(null, PostCommentPolicy.Everyone, noIndex: true);
        var inClosedBlog = Published(closed, now, "В закрытом блоге");
        var inTopic = Published(topic, now, "В теме", closed.OwnerAccountId);
        await api.SaveAsync<PostsDbContext>(listed, closedPost, inClosedBlog, inTopic);

        await CloseBlogAsync(closed, true);
        var part = await PartAsync(Month(now), 1);
        var feed = await _client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/feeds/fresh", Ct);
        await CloseBlogAsync(closed, false);
        var opened = await PartAsync(Month(now), 1);

        Assert.Equal(new[] { listed.Id, inTopic.Id }.Order(), part.Select(p => p.Id).Order());
        Assert.Equal(new[] { listed.Id, inClosedBlog.Id, inTopic.Id }.Order(), opened.Select(p => p.Id).Order());
        // The choice is for search engines only: a guest finds all four in the feed.
        Assert.Equal(4, feed.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("2026-11/1")]
    [InlineData("2026-11/0")]
    [InlineData("2026-11/2147483647")]
    [InlineData("2026-13/1")]
    [InlineData("9999-12/1")]
    [InlineData("november/1")]
    public async Task AMissingPartIsNotFound(string part)
    {
        using var response = await _client.GetAsync($"{_index}/{part}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task CloseBlogAsync(Subsite blog, bool noIndex)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/indexing")
        {
            Content = JsonContent.Create(new { noIndex }),
        };
        request.As(blog.OwnerAccountId!.Value.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string Month(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    private static Post Published(Subsite blog, DateTimeOffset at, string? title, Guid? author = null)
    {
        var post = Post.CreateDraft(author ?? blog.OwnerAccountId!.Value, blog.Id, title, PostFactory.Body("Текст."), at);
        post.Publish(at);
        return post;
    }

    // Copies of a post published a second after one another, written by the database: thousands of rows at once.
    private async Task CopyAsync(Guid postId, int count)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO posts.posts
            SELECT (jsonb_populate_record(p, jsonb_build_object(
                'id', gen_random_uuid(), 'published_at', p.published_at + n * interval '1 second'))).*
            FROM posts.posts p, generate_series(1, {count}) n
            WHERE p.id = {postId}
            """,
            Ct);
    }

    private async Task<List<PostSitemapPart>> IndexAsync() =>
        (await _client.GetFromJsonAsync<List<PostSitemapPart>>(_index, Ct))!;

    private async Task<List<SitemapPostView>> PartAsync(string month, int number) =>
        (await _client.GetFromJsonAsync<List<SitemapPostView>>($"{_index}/{month}/{number}", Ct))!;
}
