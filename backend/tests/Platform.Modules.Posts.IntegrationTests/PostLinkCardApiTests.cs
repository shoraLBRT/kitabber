using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Uploads;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// The Api host of <see cref="PostsApi"/> whose copy of a picture from a link never touches the network: the fake
/// <see cref="IMediaImports"/> stores a one-pixel PNG as the owner's upload, as the real one stores the downloaded picture.
/// </summary>
public sealed class LinkCardPostsApi : IntegrationApiFactory
{
    public LinkCardPostsApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services =>
        {
            services.AddTestAuthentication();
            services.AddSingleton<CountingImports.Counter>();
            services.AddScoped<IMediaImports, CountingImports>();
        });

    public FakeLinkPreviewFetcher Fetcher => Services.GetRequiredService<FakeLinkPreviewFetcher>();

    public int Imports => Services.GetRequiredService<CountingImports.Counter>().Count;

    public sealed class CountingImports(MediaUploads uploads, CountingImports.Counter counter) : IMediaImports
    {
        private static readonly byte[] _png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

        public async Task<MediaImport> ImportFromUrlAsync(Guid ownerAccountId, Uri url, CancellationToken cancellationToken)
        {
            counter.Add();
            await using var content = new MemoryStream(_png, writable: false);
            var result = await uploads.UploadAsync(ownerAccountId, "card.png", content, _png.Length, cancellationToken);
            var file = result.File!;
            return new MediaImport(
                new MediaFileSummary(file.Id, file.OwnerAccountId, MediaFileKind.Image, file.ContentType), null);
        }

        public sealed class Counter
        {
            private int _count;

            public int Count => Volatile.Read(ref _count);

            public void Add() => Interlocked.Increment(ref _count);

            public void Reset() => Interlocked.Exchange(ref _count, 0);
        }
    }
}

/// <summary>
/// E05-13 (ADR-0144): on saving a post the server fills each <c>link</c> block from the card it reads itself — what the
/// client sent for the title, description, site and picture is dropped — and the picture is the author's copy, served
/// with the post's other pictures; a link that cannot be read stays a plain address.
/// </summary>
public sealed class PostLinkCardApiTests(LinkCardPostsApi api) : IClassFixture<LinkCardPostsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Fetcher.Clear();
        api.Services.GetRequiredService<LinkCardPostsApi.CountingImports.Counter>().Reset();
        _client = api.CreateClient();
        _author = Guid.CreateVersion7(api.Time.GetUtcNow());
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheServerFillsTheCardAndIgnoresWhatTheClientSent()
    {
        var link = Page("https://news.test/story");
        var forged = Guid.CreateVersion7(api.Time.GetUtcNow());

        using var response = await SaveAsync(HttpMethod.Post, "/api/v1/posts", Body(link, "Подделка", forged.ToString("D")));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var post = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var data = post.GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
        Assert.Equal(link, data.GetProperty("url").GetString());
        Assert.Equal("Настоящий заголовок", data.GetProperty("title").GetString());
        Assert.Equal("Описание", data.GetProperty("description").GetString());
        Assert.Equal("Новости", data.GetProperty("siteName").GetString());
        var image = data.GetProperty("image").GetString()!;
        Assert.NotEqual(forged.ToString("D"), image);
        // The reader gets the copy's signed sources with the post, as for a photo block.
        Assert.True(post.GetProperty("images").TryGetProperty(image, out var sources));
        Assert.NotEqual(0, sources.GetArrayLength());
        Assert.Equal(1, api.Imports);
    }

    [Fact]
    public async Task AnEditKeepsTheCardWithoutCopyingThePictureAgain()
    {
        var link = Page("https://news.test/kept");
        using var created = await SaveAsync(HttpMethod.Post, "/api/v1/posts", Body(link));
        var post = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var image = post.GetProperty("body").GetProperty("blocks")[0].GetProperty("data").GetProperty("image").GetString();
        // The site went down since: the kept card stays.
        api.Fetcher.Fail(new Uri(link));

        using var edited = await SaveAsync(
            HttpMethod.Put, $"/api/v1/posts/{post.GetProperty("id").GetGuid()}", Body(link, "Другое", string.Empty));

        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var data = (await edited.Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
        Assert.Equal("Настоящий заголовок", data.GetProperty("title").GetString());
        Assert.Equal(image, data.GetProperty("image").GetString());
        Assert.Equal(1, api.Imports);
    }

    [Fact]
    public async Task ALinkThatCannotBeReadStaysAPlainAddress()
    {
        var link = new Uri("https://down.test/page");
        api.Fetcher.Fail(link);

        using var response = await SaveAsync(
            HttpMethod.Post, "/api/v1/posts", Body(link.AbsoluteUri, "Подделка", Guid.CreateVersion7(api.Time.GetUtcNow()).ToString("D")));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
        Assert.Equal(
            """{"url":"https://down.test/page","title":"","description":"","siteName":"","image":""}""",
            data.GetRawText());
        Assert.Equal(0, api.Imports);
    }

    [Fact]
    public async Task ABlockOutsideTheSchemaIsAValidationError()
    {
        using var response = await SaveAsync(HttpMethod.Post, "/api/v1/posts", Body("javascript:alert(1)"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, api.Fetcher.Calls);
    }

    private string Page(string url)
    {
        api.Fetcher.Set(new LinkPreview(
            url, "news.test", "Настоящий заголовок", "Описание", "Новости", "https://cdn.news.test/picture.png",
            null, null, null));
        return url;
    }

    private static string Body(string url, string title = "", string image = "") =>
        $$$"""
        {"blogId": null, "title": "Пост со ссылкой", "body": {"version": 1, "blocks": [{"id": "l1", "type": "link",
          "data": {"url": {{{JsonSerializer.Serialize(url)}}}, "title": {{{JsonSerializer.Serialize(title)}}},
                   "description": "", "siteName": "", "image": {{{JsonSerializer.Serialize(image)}}} }}]}}
        """;

    private async Task<HttpResponseMessage> SaveAsync(HttpMethod method, string path, string content)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json"),
        };
        request.As(_author.ToString("D"));
        return await _client.SendAsync(request, Ct);
    }
}
