using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E04-10 (FR-PROFILE, ADR-0128): «показывать посты всем» keeps the posts of a hidden profile in the feeds and on their
/// pages for guests; turned off, a guest sees none of them, while a signed-in reader still does.
/// </summary>
public sealed class HiddenProfileFeedApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ShowingPostsToEveryoneKeepsAHiddenProfilesPostsInTheFeedsForGuests()
    {
        var (author, post) = await AuthorWithPostAsync();
        await PrivacyAsync(author, hiddenProfile: true, showPostsToEveryone: true);

        Assert.Contains(post, await FeedAsync("/api/v1/feeds/fresh?limit=50", account: null));
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/posts/{post}", Ct)).StatusCode);
    }

    [Fact]
    public async Task WithoutShowingPostsToEveryoneAGuestSeesNoneOfThemButASignedInReaderDoes()
    {
        var (author, post) = await AuthorWithPostAsync();
        await PrivacyAsync(author, hiddenProfile: true, showPostsToEveryone: false);
        var reader = Guid.CreateVersion7();

        using var guestPost = await _client.GetAsync($"/api/v1/posts/{post}", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/posts/{post}");
        request.As(reader.ToString("D"));
        using var readerPost = await _client.SendAsync(request, Ct);

        Assert.DoesNotContain(post, await FeedAsync("/api/v1/feeds/fresh?limit=50", account: null));
        Assert.Contains(post, await FeedAsync("/api/v1/feeds/fresh?limit=50", reader));
        Assert.Equal(HttpStatusCode.Forbidden, guestPost.StatusCode);
        Assert.Equal(
            PostEndpoints.SignInRequiredCode,
            (await guestPost.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, readerPost.StatusCode);
    }

    [Fact]
    public async Task ShowingPostsToEveryoneOffChangesNothingWhileTheProfileIsOpen()
    {
        var (author, post) = await AuthorWithPostAsync();
        await PrivacyAsync(author, hiddenProfile: false, showPostsToEveryone: false);

        Assert.Contains(post, await FeedAsync("/api/v1/feeds/fresh?limit=50", account: null));
    }

    private async Task<(Guid Author, Guid Post)> AuthorWithPostAsync()
    {
        var now = api.Time.GetUtcNow();
        var author = Guid.CreateVersion7(now);
        var blog = Subsite.CreatePersonal(author, now);
        await api.SaveAsync<BlogsDbContext>(blog);
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var post = Post.CreateDraft(author, blog.Id, "Заголовок", PostFactory.Body("Текст."), api.Time.GetUtcNow());
        post.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(post);
        return (author, post.Id);
    }

    private async Task PrivacyAsync(Guid author, bool hiddenProfile, bool showPostsToEveryone)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/privacy")
        {
            Content = JsonContent.Create(new { hiddenProfile, showPostsToEveryone }),
        };
        request.As(author.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<List<Guid>> FeedAsync(string path, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];
    }
}
