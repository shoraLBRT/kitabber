using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-12 (FR-TG-5, ADR-0244): a post carried over from Telegram is marked by its origin and leads to its original
/// unless the author hid the link for the channel; the fresh feed and the feed of a blog keep only the posts of one
/// origin when asked — on PostgreSQL and Redis in Testcontainers.
/// </summary>
public sealed class PostOriginApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _channel = "-1002280000000";

    private HttpClient _client = null!;
    private Guid _author;
    private Subsite _blog = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _author = Guid.CreateVersion7(now);
        _blog = Subsite.CreatePersonal(_author, now);
        await api.SaveAsync<BlogsDbContext>(_blog);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task FeedsKeepThePostsOfTheAskedOrigin()
    {
        var native = await PublishAsync(fromTelegram: false);
        var carried = await PublishAsync(fromTelegram: true);

        Assert.Equal([carried, native], await IdsAsync("/api/v1/feeds/fresh"));
        Assert.Equal([carried], await IdsAsync("/api/v1/feeds/fresh?origin=telegram"));
        Assert.Equal([native], await IdsAsync("/api/v1/feeds/fresh?origin=native"));
        Assert.Equal([carried], await IdsAsync($"/api/v1/feeds/blogs/{_blog.Id}?origin=Telegram"));
        Assert.Equal([native], await IdsAsync($"/api/v1/feeds/blogs/{_blog.Id}?origin=native"));
        Assert.Equal([carried, native], await IdsAsync($"/api/v1/feeds/blogs/{_blog.Id}"));
    }

    [Fact]
    public async Task SearchIndexIsToldTheOriginOfAPost()
    {
        var native = await PublishAsync(fromTelegram: false);
        var carried = await PublishAsync(fromTelegram: true);
        await using var scope = api.Services.CreateAsyncScope();
        var source = scope.ServiceProvider.GetRequiredService<IPostSearchSource>();

        Assert.Equal(PostSearchDocument.NativeOrigin, (await source.FindAsync(native, Ct))!.Origin);
        Assert.Equal(PostSearchDocument.TelegramOrigin, (await source.FindAsync(carried, Ct))!.Origin);
    }

    [Fact]
    public async Task UnknownOriginIsRefused()
    {
        using var fresh = await _client.GetAsync(new Uri("/api/v1/feeds/fresh?origin=vk", UriKind.Relative), Ct);
        using var blog = await _client.GetAsync(new Uri($"/api/v1/feeds/blogs/{_blog.Id}?origin=vk", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, fresh.StatusCode);
        Assert.True((await fresh.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").TryGetProperty("origin", out _));
        Assert.Equal(HttpStatusCode.BadRequest, blog.StatusCode);
    }

    [Fact]
    public async Task HiddenLinkLeavesTheMarkButNotTheLinkOnThePostAndTheCard()
    {
        var channel = BlogChannel.Link(_blog.Id, _channel, new Uri("https://t.me/origin_test"), api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(channel);
        var carried = await PublishAsync(fromTelegram: true);

        var shown = await PostAsync(carried);
        await HideLinkAsync();
        var hidden = await PostAsync(carried);
        var card = await CardAsync();

        Assert.Equal("https://t.me/origin_test/7", shown.GetProperty("source").GetProperty("url").GetString());
        Assert.Equal("telegram", hidden.GetProperty("origin").GetString());
        Assert.Equal(_channel, hidden.GetProperty("source").GetProperty("channel").GetString());
        Assert.Equal(JsonValueKind.Null, hidden.GetProperty("source").GetProperty("url").ValueKind);
        Assert.Equal("telegram", card.GetProperty("origin").GetString());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("source").GetProperty("url").ValueKind);
    }

    private async Task HideLinkAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        var channel = await db.Channels.SingleAsync(c => c.Channel == _channel, Ct);
        channel.ChangeOriginalLink(false);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<JsonElement> PostAsync(Guid id) =>
        await _client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{id}", Ct);

    private async Task<JsonElement> CardAsync()
    {
        // Past the lifetime of a cached page (ADR-0080).
        api.Time.Advance(FeedPageCache.Lifetime + TimeSpan.FromSeconds(1));
        var page = await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh", Ct);
        return page.GetProperty("items")[0].GetProperty("post");
    }

    private async Task<List<Guid>> IdsAsync(string path)
    {
        var page = await _client.GetFromJsonAsync<JsonElement>(path, Ct);
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];
    }

    private async Task<Guid> PublishAsync(bool fromTelegram)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var now = api.Time.GetUtcNow();
        var post = fromTelegram
            ? Post.CreateImported(
                _author, _blog.Id, "Из канала", PostFactory.Body("Текст из канала."),
                new PostSource(_channel, "7", new Uri("https://t.me/origin_test/7"), now), now)
            : Post.CreateDraft(_author, _blog.Id, "Отсюда", PostFactory.Body("Текст платформы."), now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        return post.Id;
    }
}
