using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Editor.Contracts;
using Platform.Seeding;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>The Api host with the Posts module and its demo seeder, on PostgreSQL and Redis in Testcontainers, signed in by the test scheme.</summary>
public sealed class PostsApi : IntegrationApiFactory
{
    public PostsApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        WithModule(services =>
        {
            services.AddTestAuthentication();
            services.AddDemoSeeder<PostsDemoSeeder>();
        });
        // Tests flush the views themselves: a test that moves the clock would also start the host's own flush, which
        // then raced the test for the batch (#435).
        WithSetting(PostsSettings.ViewFlushSecondsKey, "0");
    }
}

/// <summary>
/// E07-01: create, read, edit and delete a post through <c>/api/v1/posts</c>, with the rights of the author, of other
/// accounts and of anonymous readers, and the body checked by the block schemas.
/// </summary>
public sealed class PostApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _validBody = """
        {"version": 1, "blocks": [
          {"id": "p1", "type": "paragraph", "data": {"text": "<a href=\"javascript:alert(1)\">Привет</a>"}}
        ]}
        """;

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
    public async Task AuthorCreatesANativeDraftInTheirPersonalBlog()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(title: " Первый пост "), _author);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var post = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = post.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/posts/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(_author, post.GetProperty("authorAccountId").GetGuid());
        Assert.Equal("Первый пост", post.GetProperty("title").GetString());
        Assert.Equal("draft", post.GetProperty("status").GetString());
        Assert.Equal("native", post.GetProperty("origin").GetString());
        Assert.Equal(JsonValueKind.Null, post.GetProperty("source").ValueKind);
        Assert.Equal(JsonValueKind.Null, post.GetProperty("publishedAt").ValueKind);
        // The body is stored cleaned, as the Editor's validator returned it.
        Assert.Equal("<a rel=\"nofollow ugc noopener noreferrer\">Привет</a>",
            post.GetProperty("body").GetProperty("blocks")[0].GetProperty("data").GetProperty("text").GetString());

        await using var scope = api.Services.CreateAsyncScope();
        var personal = await scope.ServiceProvider.GetRequiredService<PersonalBlogs>().FindAsync(_author, Ct);
        Assert.Equal(personal!.Id, post.GetProperty("blogId").GetGuid());
    }

    [Fact]
    public async Task AnyAccountPostsInATopic()
    {
        var topic = await SaveTopicAsync();

        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(blogId: topic.Id), _stranger);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(topic.Id, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("blogId").GetGuid());
    }

    [Fact]
    public async Task NoOnePostsInAnotherAccountsPersonalBlog()
    {
        var blog = await SavePersonalBlogAsync(_author);

        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(blogId: blog.Id), _stranger);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("posts.blog_forbidden", await CodeOf(response));
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task UnknownBlogIsAValidationError()
    {
        using var response = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(blogId: Guid.CreateVersion7(api.Time.GetUtcNow())), _author);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["blogId"], await ErrorFieldsOf(response));
    }

    [Fact]
    public async Task BodyOutsideTheBlockSchemasIsAValidationError()
    {
        const string body = """{"version": 1, "blocks": [{"id": "x", "type": "marquee", "data": {}}]}""";

        using var invalid = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: body), _author);
        using var missing = await SendAsync(HttpMethod.Post, "/api/v1/posts", """{"title": "Без тела"}""", _author);

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(["body.blocks[0].type"], await ErrorFieldsOf(invalid));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(["body"], await ErrorFieldsOf(missing));
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task CreatingNeedsSignIn()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(), account: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task DraftIsSeenOnlyByItsAuthor()
    {
        var draft = await SavePostAsync(publish: false);

        using var asAuthor = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{draft.Id}", content: null, _author);
        using var asStranger = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{draft.Id}", content: null, _stranger);
        using var anonymous = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{draft.Id}", content: null, account: null);

        Assert.Equal(HttpStatusCode.OK, asAuthor.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, asStranger.StatusCode);
        Assert.Equal("posts.post_not_found", await CodeOf(asStranger));
        Assert.Equal(HttpStatusCode.NotFound, anonymous.StatusCode);
    }

    [Fact]
    public async Task AnyoneReadsAPublishedPost()
    {
        var post = await SavePostAsync(publish: true);

        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post.Id}", content: null, account: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("published", view.GetProperty("status").GetString());
        Assert.Equal(post.PublishedAt, view.GetProperty("publishedAt").GetDateTimeOffset());
        Assert.Equal(post.Title, view.GetProperty("title").GetString());
        Assert.Equal(PostSlug.From(post.Title), view.GetProperty("slug").GetString());
        Assert.NotNull(view.GetProperty("slug").GetString());
    }

    [Fact]
    public async Task CarriedOverPostShowsItsOriginAndSource()
    {
        var post = Post.CreateImported(
            _author, Guid.CreateVersion7(api.Time.GetUtcNow()), null, PostFactory.Body("Из канала."),
            new PostSource("-1001234567890", "42", new Uri("https://t.me/channel/42"), api.Time.GetUtcNow()),
            api.Time.GetUtcNow());
        post.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(post);

        var view = await (await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post.Id}", content: null, account: null))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal("telegram", view.GetProperty("origin").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("slug").ValueKind); // no title: the address is the id alone
        var source = view.GetProperty("source");
        Assert.Equal("-1001234567890", source.GetProperty("channel").GetString());
        Assert.Equal("42", source.GetProperty("message").GetString());
        Assert.Equal("https://t.me/channel/42", source.GetProperty("url").GetString());
    }

    [Fact]
    public async Task DatabaseKeepsOnePostPerExternalMessage()
    {
        var source = new PostSource("channel", "1", Url: null, api.Time.GetUtcNow());
        var blog = Guid.CreateVersion7(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(
            Post.CreateImported(_author, blog, null, PostFactory.Body("a"), source, api.Time.GetUtcNow()));
        var twin = Post.CreateImported(_author, blog, null, PostFactory.Body("b"), source, api.Time.GetUtcNow());

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => api.SaveAsync<PostsDbContext>(twin));
        Assert.Contains(PostsDbContext.SourceIndex, error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DatabaseKeepsTheLinkAndTheDateOfTheOriginal()
    {
        var published = api.Time.GetUtcNow().AddYears(-2);
        var source = new PostSource("-1001234567890", "42", new Uri("https://t.me/channel/42"), published);
        var post = Post.CreateImported(
            _author, Guid.CreateVersion7(api.Time.GetUtcNow()), null, PostFactory.Body("a"), source, api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(post);

        await using var scope = api.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.SingleAsync(p => p.Id == post.Id, Ct);
        Assert.Equal(source, stored.Source);
    }

    [Fact]
    public async Task AuthorEditsTheTitleTheBodyAndTheBlog()
    {
        var post = await SavePostAsync(publish: true);
        var topic = await SaveTopicAsync();
        api.Time.Advance(TimeSpan.FromMinutes(5));
        var body = """{"version": 1, "blocks": [{"id": "h", "type": "header", "data": {"text": "Новое", "level": 2}}]}""";

        using var response = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{post.Id}", Input(blogId: topic.Id, title: "", body: body), _author);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(topic.Id, view.GetProperty("blogId").GetGuid());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("title").ValueKind);
        Assert.Equal("header", view.GetProperty("body").GetProperty("blocks")[0].GetProperty("type").GetString());
        Assert.Equal(api.Time.GetUtcNow(), view.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(post.CreatedAt, view.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal("published", view.GetProperty("status").GetString());
    }

    [Fact]
    public async Task EditWithoutABlogKeepsThePostWhereItIs()
    {
        var post = await SavePostAsync(publish: false);

        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}", Input(title: "Другой"), _author);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(post.BlogId, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("blogId").GetGuid());
    }

    [Fact]
    public async Task EditFromAnOlderRevisionIsAConflictAndOverwritesNothing()
    {
        // E05-22, ADR-0131: two tabs of one draft — the first save wins, the second one is refused, not lost unseen.
        var draft = await SavePostAsync(publish: false);

        using var first = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{draft.Id}", Revised(Input(title: "Из первой вкладки"), 1), _author);
        using var second = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{draft.Id}", Revised(Input(title: "Из второй вкладки"), 1), _author);
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{draft.Id}", null, _author);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(2, (await first.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("revision").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("posts.revision_conflict", await CodeOf(second));
        var view = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Из первой вкладки", view.GetProperty("title").GetString());
        Assert.Equal(2, view.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task EditWithoutARevisionEditsWhateverThePostIsNow()
    {
        var draft = await SavePostAsync(publish: false);

        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{draft.Id}", Input(title: "Без версии"), _author);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task OnlyTheAuthorEditsAPost()
    {
        var published = await SavePostAsync(publish: true);
        var draft = await SavePostAsync(publish: false);
        var others = await SavePersonalBlogAsync(_stranger);

        using var stranger = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{published.Id}", Input(), _stranger);
        using var strangersDraft = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{draft.Id}", Input(), _stranger);
        using var anonymous = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{published.Id}", Input(), account: null);
        using var intoOthersBlog = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{published.Id}", Input(blogId: others.Id), _author);
        using var badBody = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{published.Id}", Input(body: """{"version": 99, "blocks": []}"""), _author);

        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal("posts.not_author", await CodeOf(stranger));
        Assert.Equal(HttpStatusCode.NotFound, strangersDraft.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, intoOthersBlog.StatusCode);
        Assert.Equal("posts.blog_forbidden", await CodeOf(intoOthersBlog));
        Assert.Equal(HttpStatusCode.BadRequest, badBody.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts
            .SingleAsync(p => p.Id == published.Id, Ct);
        Assert.Equal(published.Title, saved.Title);
        Assert.Equal(published.BlogId, saved.BlogId);
    }

    [Fact]
    public async Task AuthorDeletesAPostSoftly()
    {
        var post = await SavePostAsync(publish: true);
        api.Time.Advance(TimeSpan.FromMinutes(1));

        using var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post.Id}", content: null, _author);
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post.Id}", content: null, _author);
        using var again = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post.Id}", content: null, _author);
        using var edit = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}", Input(), _author);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        // The row stays, marked as deleted.
        await using var scope = api.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.IgnoreQueryFilters()
            .SingleAsync(p => p.Id == post.Id, Ct);
        Assert.Equal(api.Time.GetUtcNow(), row.DeletedAt);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task OnlyTheAuthorDeletesAPost()
    {
        var post = await SavePostAsync(publish: true);

        using var stranger = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post.Id}", content: null, _stranger);
        using var anonymous = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post.Id}", content: null, account: null);

        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal("posts.not_author", await CodeOf(stranger));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task DemoPostsAreSeededOnceWithBodiesTheEditorAccepts()
    {
        Assert.Equal(PostsDemoSeeder.Count, await api.SeedDemoAsync());
        var again = await api.SeedDemoAsync();

        Assert.Equal(0, again);
        Assert.Equal(PostsDemoSeeder.Count, await CountAsync());
        await using var scope = api.Services.CreateAsyncScope();
        var validator = scope.ServiceProvider.GetRequiredService<IBlockDocumentValidator>();
        var bodies = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.Select(p => p.Body).ToListAsync(Ct);
        Assert.All(bodies, body => Assert.True(validator.Validate(JsonDocument.Parse(body).RootElement).IsValid));
    }

    [Fact]
    public async Task PostWithTheAuthorsImageGivesItsSources()
    {
        var image = await UploadAsync(_author, "photo.png");

        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: ImageBody(image)), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var view = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{view.GetProperty("id").GetGuid()}", null, _author);
        var readView = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);

        foreach (var post in new[] { view, readView })
        {
            var data = post.GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
            Assert.Equal(image.ToString("D"), data.GetProperty("media").GetString());
            Assert.Equal("Подпись", data.GetProperty("caption").GetString());
            var sources = post.GetProperty("images").GetProperty(image.ToString("D"));
            Assert.Equal(
                PostImages.Variants.Select(v => v.Width),
                sources.EnumerateArray().Select(s => s.GetProperty("width").GetInt32()));
            Assert.All(sources.EnumerateArray(), s => Assert.StartsWith(
                PlatformApiFactory.ImgproxyBaseUrl, s.GetProperty("url").GetString(), StringComparison.Ordinal));
            // The sample only starts like a PNG: it cannot be decoded, so it has no preview (ADR-0067).
            Assert.Empty(post.GetProperty("imagePreviews").EnumerateObject());
        }
    }

    [Fact]
    public async Task PostWithARealImageGivesItsPreview()
    {
        // A real PNG of one opaque pixel.
        var image = await UploadAsync(_author, "dot.png", Convert.FromBase64String(_onePixelPng));

        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: ImageBody(image)), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, _author);
        var view = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);

        var preview = view.GetProperty("imagePreviews").GetProperty(image.ToString("D"));
        Assert.Matches("^#[0-9a-f]{6}$", preview.GetProperty("color").GetString());
        Assert.StartsWith("data:image/webp;base64,", preview.GetProperty("image").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostWithAnAnimatedGifGivesItsLoopingVideoOnceReady()
    {
        // Two frames of one pixel: the upload queues the looping video (ADR-0164); the workers are stood in for below.
        byte[] frame = [0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0x02, 0x02, 0x44, 0x01, 0x00];
        byte[] gif = [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, .. frame, .. frame, 0x3B];
        var image = await UploadAsync(_author, "loop.gif", gif);
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: ImageBody(image)), _author);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var pending = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, _author);
        Assert.Empty((await pending.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("imageLoops").EnumerateObject());

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var updated = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE media.media_loops SET status = 'Ready', output_key = 'loops/x', mp4size = 10, webm_size = 8 WHERE file_id = {image}",
                Ct);
            Assert.Equal(1, updated);
        }

        using var ready = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, _author);
        var loop = (await ready.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("imageLoops").GetProperty(image.ToString("D"));
        Assert.Equal($"/api/v1/media/{image}/loop/loop.mp4", loop.GetProperty("mp4Url").GetString());
        Assert.Equal($"/api/v1/media/{image}/loop/loop.webm", loop.GetProperty("webmUrl").GetString());
    }

    [Fact]
    public async Task PostWithAnotherAccountsOrAMissingImageIsAValidationError()
    {
        var theirs = await UploadAsync(_stranger, "theirs.png");

        using var stranger = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: ImageBody(theirs)), _author);
        using var missing = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(body: ImageBody(Guid.CreateVersion7())), _author);

        foreach (var response in new[] { stranger, missing })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.True(errors.TryGetProperty("body.blocks[0].data.media", out _));
        }

        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task VideoBlockTakesOnlyTheAuthorsOwnVideo()
    {
        // An MP4 header: the API takes it as a video and queues its processing (ADR-0135); the block does not wait for it.
        byte[] mp4 = [0x00, 0x00, 0x00, 0x20, .. "ftypisom"u8, 0x00, 0x00, 0x02, 0x00, .. "isomiso2mp41"u8, .. new byte[480]];
        var own = await UploadAsync(_author, "clip.mp4", mp4);
        var theirs = await UploadAsync(_stranger, "theirs.mp4", mp4);
        var picture = await UploadAsync(_author, "picture.png");

        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: VideoBody(own)), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var data = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
        Assert.Equal(own.ToString("D"), data.GetProperty("media").GetString());
        Assert.Equal("Ролик", data.GetProperty("caption").GetString());

        foreach (var refused in new[] { theirs, picture, Guid.CreateVersion7() })
        {
            using var response = await SendAsync(
                HttpMethod.Post, "/api/v1/posts", Input(body: VideoBody(refused)), _author);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.Equal(
                "Такого видео нет среди ваших загрузок.",
                errors.GetProperty("body.blocks[0].data.media")[0].GetString());
        }

        // A video is not a picture either.
        using var asImage = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: ImageBody(own)), _author);
        Assert.Equal(HttpStatusCode.BadRequest, asImage.StatusCode);
    }

    private static string VideoBody(Guid media) => $$$"""
        {"version": 1, "blocks": [{"id": "v1", "type": "video", "data": {"media": "{{{media}}}", "caption": "Ролик"}}]}
        """;

    [Fact]
    public async Task AudioAndFileBlocksTakeOnlyTheAuthorsOwnFilesOfTheirKind()
    {
        byte[] mp3 = [.. "ID3"u8, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, .. new byte[300]];
        byte[] pdf = [.. "%PDF-1.7\n"u8, .. new byte[300]];
        var audio = await UploadAsync(_author, "voice.mp3", mp3);
        var file = await UploadAsync(_author, "Статья  полностью.pdf", pdf);
        var theirs = await UploadAsync(_stranger, "theirs.pdf", pdf);

        using var created = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(body: AttachmentsBody(audio, file, "Статья полностью.pdf", pdf.Length)), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var blocks = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("body").GetProperty("blocks");
        Assert.Equal(audio.ToString("D"), blocks[0].GetProperty("data").GetProperty("media").GetString());
        Assert.Equal("Статья полностью.pdf", blocks[1].GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(pdf.Length, blocks[1].GetProperty("data").GetProperty("size").GetInt64());

        // Someone else's file, a file of another kind and a name or a size other than the upload's are refused.
        foreach (var (body, path, message) in new[]
        {
            (AttachmentsBody(audio, theirs, "theirs.pdf", pdf.Length), "body.blocks[1].data.media", PostImages.NotYourFileMessage),
            (AttachmentsBody(file, file, "Статья полностью.pdf", pdf.Length), "body.blocks[0].data.media", PostImages.NotYourAudioMessage),
            (AttachmentsBody(audio, audio, "voice.mp3", mp3.Length), "body.blocks[1].data.media", PostImages.NotYourFileMessage),
            (AttachmentsBody(audio, file, "Отчёт.pdf", pdf.Length), "body.blocks[1].data.name", PostImages.FileMismatchMessage),
            (AttachmentsBody(audio, file, "Статья полностью.pdf", 1), "body.blocks[1].data.name", PostImages.FileMismatchMessage),
        })
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: body), _author);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.Equal(message, errors.GetProperty(path)[0].GetString());
        }
    }

    private static string AttachmentsBody(Guid audio, Guid file, string name, long size) => $$$"""
        {"version": 1, "blocks": [
          {"id": "a1", "type": "audio", "data": {"media": "{{{audio}}}", "caption": "Голос"}},
          {"id": "f1", "type": "file", "data": {"media": "{{{file}}}", "name": "{{{name}}}", "size": {{{size}}}}}]}
        """;

    [Fact]
    public async Task GalleryGivesTheSourcesOfEveryPictureAndRefusesAnotherAccountsPicture()
    {
        var first = await UploadAsync(_author, "one.png");
        var second = await UploadAsync(_author, "two.png");
        var theirs = await UploadAsync(_stranger, "theirs.png");

        using var created = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(body: GalleryBody(first, second)), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var view = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var items = view.GetProperty("body").GetProperty("blocks")[0].GetProperty("data").GetProperty("items");
        Assert.Equal(
            [second.ToString("D"), first.ToString("D")],
            items.EnumerateArray().Select(i => i.GetProperty("media").GetString()));
        Assert.True(view.GetProperty("images").TryGetProperty(first.ToString("D"), out _));
        Assert.True(view.GetProperty("images").TryGetProperty(second.ToString("D"), out _));

        using var refused = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(body: GalleryBody(first, theirs)), _author);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var errors = (await refused.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("body.blocks[0].data.items[0].media", out _));
    }

    [Fact]
    public async Task PersonPhotoIsTheAuthorsOwnPictureAndComesWithItsSources()
    {
        // E05-19, ADR-0159: the photo of a person's card is an upload of the author, served as any picture of the post.
        var own = await UploadAsync(_author, "anna.png");
        var theirs = await UploadAsync(_stranger, "theirs.png");

        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: PersonBody(own)), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var view = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var data = view.GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
        Assert.Equal(own.ToString("D"), data.GetProperty("photo").GetString());
        Assert.Equal("Анна Петрова", data.GetProperty("name").GetString());
        Assert.True(view.GetProperty("images").TryGetProperty(own.ToString("D"), out _));

        foreach (var refused in new[] { theirs, Guid.CreateVersion7() })
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: PersonBody(refused)), _author);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.Equal(PostImages.NotYoursMessage, errors.GetProperty("body.blocks[0].data.photo")[0].GetString());
        }

        // Without a photo the card is a name and a caption; the number block next to it needs only its value.
        const string withoutPhoto = """
            {"version": 1, "blocks": [
              {"id": "p1", "type": "person", "data": {"name": "Анна"}},
              {"id": "n1", "type": "number", "data": {"value": "42 %", "caption": "рост за год"}}]}
            """;
        using var plain = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: withoutPhoto), _author);
        Assert.Equal(HttpStatusCode.Created, plain.StatusCode);
    }

    private static string PersonBody(Guid photo) => $$"""
        {"version": 1, "blocks": [{"id": "p1", "type": "person",
          "data": {"photo": "{{photo}}", "name": "Анна Петрова", "caption": "Главный редактор"} }]}
        """;

    [Fact]
    public async Task GalleryOverTheServersLimitIsAValidationError()
    {
        // Eleven: one over the limit of the Editor module's schema (BlockSchemas.GalleryMaxItems, ADR-0133).
        var pictures = Enumerable.Range(0, 11)
            .Select(i => $$"""{"media": "{{Guid.CreateVersion7():D}}", "width": 4, "height": 3}""");
        var body = $$$"""
            {"version": 1, "blocks": [{"id": "g1", "type": "gallery", "data": {"items": [{{{string.Join(", ", pictures)}}}]}}]}
            """;

        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(body: body), _author);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("body.blocks[0].data.items", out _));
        Assert.Equal(0, await CountAsync());
    }

    // The second picture first: the gallery keeps the order the author gave.
    private static string GalleryBody(Guid first, Guid second) => $$$"""
        {"version": 1, "blocks": [{"id": "g1", "type": "gallery", "data": {"items": [
          {"media": "{{{second}}}", "width": 800, "height": 600}, {"media": "{{{first}}}", "width": 600, "height": 800}]}}]}
        """;

    private static string ImageBody(Guid media) => $$"""
        {"version": 1, "blocks": [{"id": "i1", "type": "image",
          "data": {"media": "{{media}}", "width": 800, "height": 600, "caption": "Подпись"} }]}
        """;

    private const string _onePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";

    private async Task<Guid> UploadAsync(Guid account, string fileName, byte[]? content = null)
    {
        byte[] png = content ?? [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, .. "IHDR"u8, .. new byte[240]];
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

    private static string Input(Guid? blogId = null, string? title = "Заголовок", string body = _validBody) =>
        $$"""{"blogId": {{(blogId is { } id ? $"\"{id}\"" : "null")}}, "title": {{JsonSerializer.Serialize(title)}}, "body": {{body}}}""";

    // The input of an edit made from the given revision (ADR-0131).
    private static string Revised(string input, int revision) =>
        $$"""{{input[..^1]}}, "expectedRevision": {{revision}}}""";

    private async Task<Post> SavePostAsync(bool publish)
    {
        var post = new PostFactory(api.Data).Build();
        var mine = Post.CreateDraft(_author, post.BlogId, post.Title, post.Body, api.Time.GetUtcNow());
        if (publish)
        {
            mine.Publish(api.Time.GetUtcNow());
        }

        await api.SaveAsync<PostsDbContext>(mine);
        return mine;
    }

    private async Task<Subsite> SaveTopicAsync()
    {
        var topic = new Subsite
        {
            Id = Guid.CreateVersion7(api.Time.GetUtcNow()),
            Type = SubsiteType.Topic,
            CreatedAt = api.Time.GetUtcNow(),
        };
        await api.SaveAsync<BlogsDbContext>(topic);
        return topic;
    }

    private async Task<Subsite> SavePersonalBlogAsync(Guid owner)
    {
        var blog = Subsite.CreatePersonal(owner, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(blog);
        return blog;
    }

    private async Task<int> CountAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.CountAsync(Ct);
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

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    private static async Task<string[]> ErrorFieldsOf(HttpResponseMessage response) =>
        [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").EnumerateObject()
            .Select(e => e.Name).Order(StringComparer.Ordinal)];
}
