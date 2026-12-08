using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E05-24 (ADR-0150): the settings of publishing through <c>/api/v1/posts</c>. The cover is an image the author
/// uploaded, given back with the sources of the card and the absolute link of the link preview, and shown on the card
/// in a feed; who may comment is one of three names, kept by an edit that does not name it.
/// </summary>
public sealed class PostSettingsApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _body = """{"version": 1, "blocks": [{"id": "p1", "type": "paragraph", "data": {"text": "Текст"}}]}""";

    private HttpClient _client = null!;
    private Guid _author;
    private Guid _stranger;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = Guid.CreateVersion7(api.Time.GetUtcNow());
        _stranger = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(1));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PostKeepsItsOwnCoverAndWhoMayComment()
    {
        var cover = await UploadAsync(_author, "cover.png");

        using var created = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(cover: cover, comments: "subscribers"), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, _author);
        var view = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal("subscribers", view.GetProperty("comments").GetString());
        var shown = view.GetProperty("cover");
        Assert.Equal(cover, shown.GetProperty("media").GetGuid());
        Assert.Equal(
            PostImages.CoverVariants.Select(v => v.Width),
            shown.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("width").GetInt32()));
        var preview = shown.GetProperty("openGraphImage").GetString()!;
        Assert.StartsWith(PlatformApiFactory.ImgproxyBaseUrl, preview, StringComparison.Ordinal);
        Assert.Contains("/rs:fill:1200:630:0/g:ce/", preview, StringComparison.Ordinal);
        Assert.EndsWith(".jpg", preview, StringComparison.Ordinal);
        // The picture of a link to the post (E17-01, ADR-0207) is the cover.
        Assert.Equal(preview, view.GetProperty("openGraphImage").GetString());
    }

    [Fact]
    public async Task ThePictureOfALinkIsTheCoverOrElseTheFirstPictureOfThePost()
    {
        var cover = await UploadAsync(_author, "cover.png");
        var first = await UploadAsync(_author, "first.png");
        var second = await UploadAsync(_author, "second.png");

        var plain = await OpenGraphImageAsync(null);
        var own = await OpenGraphImageAsync(cover);
        var pictured = await OpenGraphImageAsync(null, first, second);
        var same = await OpenGraphImageAsync(first);
        var both = await OpenGraphImageAsync(cover, first);

        Assert.Null(plain);
        Assert.NotNull(own);
        Assert.Equal(own, both);
        Assert.Equal(same, pictured);
        Assert.Contains("/rs:fill:1200:630:0/g:ce/", pictured, StringComparison.Ordinal);
        Assert.EndsWith(".jpg", pictured, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditWithoutTheChoiceKeepsItAndWithoutACoverTakesItOff()
    {
        var cover = await UploadAsync(_author, "cover.png");
        using var created = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(cover: cover, comments: "nobody"), _author);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using var edited = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", Input(), _author);

        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var view = await edited.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("nobody", view.GetProperty("comments").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("cover").ValueKind);
    }

    [Fact]
    public async Task ACoverThatIsNotTheAuthorsImageAndAnUnknownChoiceAreValidationErrors()
    {
        var theirs = await UploadAsync(_stranger, "theirs.png");

        using var stranger = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(cover: theirs), _author);
        using var missing = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(cover: Guid.CreateVersion7()), _author);
        using var unknown = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(comments: "friends"), _author);

        foreach (var (response, field) in new[] { (stranger, "cover"), (missing, "cover"), (unknown, "comments") })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.True(errors.TryGetProperty(field, out _), field);
        }

        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.CountAsync(Ct));
    }

    [Fact]
    public async Task TheCardInAFeedShowsTheCover()
    {
        var cover = await UploadAsync(_author, "cover.png");
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(_author, Guid.CreateVersion7(now), "С обложкой", PostFactory.Body("Текст."), now);
        post.Configure(cover, PostCommentPolicy.Everyone);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);

        var page = await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh", Ct);

        var card = page.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("post").GetProperty("id").GetGuid() == post.Id);
        Assert.Equal(cover, card.GetProperty("post").GetProperty("cover").GetProperty("media").GetGuid());
    }

    [Fact]
    public async Task ANewPostWithoutItsOwnChoiceTakesTheDefaultOfTheAuthorsBlog()
    {
        using var set = await SendAsync(
            HttpMethod.Put, "/api/v1/profiles/me/comments", JsonSerializer.Serialize(new { comments = "nobody" }), _author);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);

        using var plain = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(), _author);
        using var chosen = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(comments: "everyone"), _author);
        using var stranger = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(), _stranger);

        Assert.Equal(HttpStatusCode.Created, plain.StatusCode);
        Assert.Equal("nobody", (await plain.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("comments").GetString());
        Assert.Equal("everyone", (await chosen.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("comments").GetString());
        Assert.Equal("everyone", (await stranger.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("comments").GetString());
    }

    // #586 (ADR-0228): the choice goes from the draft to the published post and stays through the edits that do not name it.
    [Fact]
    public async Task TheAuthorClosesAPostToSearchEnginesAndOpensItAgain()
    {
        var account = new Account { Id = _author, CreatedAt = api.Time.GetUtcNow() };
        account.ConfirmEmail("author@example.com", "author@example.com", api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);

        using var plain = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(), _author);
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(noIndex: true), _author);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", null, _author);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        using var guest = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, null);
        using var edited = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", Input(), _author);
        using var opened = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", Input(noIndex: false), _author);
        // Version 1 is the text as published, when the post was closed: an old text does not change the choice.
        using var restored = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/versions/1/restore", "{}", _author);

        Assert.False(await NoIndexOf(plain));
        Assert.True(await NoIndexOf(guest));
        Assert.True(await NoIndexOf(edited));
        Assert.False(await NoIndexOf(opened));
        Assert.False(await NoIndexOf(restored));
    }

    private static async Task<bool> NoIndexOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("noIndex").GetBoolean();

    // The link the API gives for a new post with the pictures in its text.
    private async Task<string?> OpenGraphImageAsync(Guid? cover, params Guid[] pictures)
    {
        var blocks = pictures
            .Select((media, i) => (object)new
            {
                id = $"img{i}",
                type = "image",
                data = new { media, width = 800, height = 600 },
            })
            .Prepend(new { id = "text", type = "paragraph", data = new { text = "Текст." } });
        var input = JsonSerializer.Serialize(new { title = "Заголовок", body = new { version = 1, blocks }, cover });
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", input, _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("openGraphImage").GetString();
    }

    private static string Input(Guid? cover = null, string? comments = null, bool? noIndex = null) =>
        JsonSerializer.Serialize(
            new { title = "Заголовок", body = JsonDocument.Parse(_body).RootElement, cover, comments, noIndex });

    private async Task<Guid> UploadAsync(Guid account, string fileName)
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, .. "IHDR"u8, .. new byte[240]];
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media")
        {
            Content = new MultipartFormDataContent { { file, "file", fileName } },
        };
        request.As(account.ToString("D"));

        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? content, Guid? account)
    {
        using var request = new HttpRequestMessage(method, path);
        if (content is not null)
        {
            request.Content = new StringContent(content, Encoding.UTF8, "application/json");
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
