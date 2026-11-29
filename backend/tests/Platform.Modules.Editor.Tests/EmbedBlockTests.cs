using System.Net;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Editor.Tests;

/// <summary>The embed allow list and the «Эмбед» block (E05-14, ADR-0140).</summary>
public sealed class EmbedBlockTests
{
    private static readonly JsonSerializerOptions _readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=10", "youtube", "dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=abc", "youtube", "dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/shorts/dQw4w9WgXcQ", "youtube", "dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://rutube.ru/video/C0FFEE0123456789abcdef0123456789/", "rutube", "c0ffee0123456789abcdef0123456789", "https://rutube.ru/video/c0ffee0123456789abcdef0123456789/")]
    [InlineData("https://rutube.ru/play/embed/c0ffee0123456789abcdef0123456789", "rutube", "c0ffee0123456789abcdef0123456789", "https://rutube.ru/video/c0ffee0123456789abcdef0123456789/")]
    [InlineData("https://vk.com/video-22822305_456242110", "vk", "-22822305_456242110", "https://vkvideo.ru/video-22822305_456242110")]
    [InlineData("https://vkvideo.ru/video123_456", "vk", "123_456", "https://vkvideo.ru/video123_456")]
    [InlineData("https://vk.com/videos-1?z=video-1_2%2Fpl_-1_-2", "vk", "-1_2", "https://vkvideo.ru/video-1_2")]
    [InlineData("https://vk.com/video_ext.php?oid=-1&id=2&hash=x", "vk", "-1_2", "https://vkvideo.ru/video-1_2")]
    [InlineData("https://t.me/Durov/123", "telegram", "durov/123", "https://t.me/durov/123")]
    [InlineData("https://t.me/s/durov/123", "telegram", "durov/123", "https://t.me/durov/123")]
    [InlineData("https://vimeo.com/76979871", "vimeo", "76979871", "https://vimeo.com/76979871")]
    public void RecognisesALinkOfTheAllowList(string url, string service, string id, string canonical)
    {
        Assert.Equal(new EmbedLink(service, id, canonical), EmbedLinks.Recognize(url));
    }

    [Theory]
    [InlineData("https://example.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com.evil.test/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/@channel")]
    [InlineData("https://rutube.ru/video/not-hex/")]
    [InlineData("https://vk.com/durov")]
    [InlineData("https://t.me/c/123/456")]
    [InlineData("https://t.me/durov")]
    [InlineData("https://x.com/user/status/1")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user@www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("not a link")]
    public void AnyOtherLinkIsNotAnEmbed(string url) => Assert.Null(EmbedLinks.Recognize(url));

    [Fact]
    public void KeepsTheServiceAndIdOfTheLinkInCanonicalForm()
    {
        var result = Validate("""
            {"service": "rutube", "id": "c0ffee0123456789abcdef0123456789",
             "url": "https://rutube.ru/play/embed/C0FFEE0123456789ABCDEF0123456789#x", "title": "  Ролик\n о <b>котах</b> "}
            """);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(
            """{"version":1,"blocks":[{"id":"e1","type":"embed","data":{"service":"rutube","id":"c0ffee0123456789abcdef0123456789","""
            + "\"url\":\"https://rutube.ru/video/c0ffee0123456789abcdef0123456789/\",\"title\":\"Ролик о <b>котах</b>\",\"caption\":\"\"}}]}",
            result.Document!.ToJsonString(_readable));
    }

    [Fact]
    public void KeepsALinkCardWithoutAnId()
    {
        var result = Validate("""{"service": "link", "url": "https://example.com/a#b", "title": "Пример"}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal("https://example.com/a", data["url"]!.GetValue<string>());
        Assert.Equal(string.Empty, data["id"]!.GetValue<string>());
    }

    [Theory]
    // The client names a service or an id the link does not have: an iframe of its choice never gets through.
    [InlineData("""{"service": "youtube", "id": "dQw4w9WgXcQ", "url": "https://evil.test/embed/dQw4w9WgXcQ"}""", "url")]
    [InlineData("""{"service": "youtube", "id": "AAAAAAAAAAA", "url": "https://youtu.be/dQw4w9WgXcQ"}""", "url")]
    [InlineData("""{"service": "vk", "id": "dQw4w9WgXcQ", "url": "https://youtu.be/dQw4w9WgXcQ"}""", "url")]
    [InlineData("""{"service": "iframe", "url": "https://youtu.be/dQw4w9WgXcQ"}""", "service")]
    [InlineData("""{"service": "link", "id": "x", "url": "https://example.com"}""", "id")]
    [InlineData("""{"service": "link", "url": "javascript:alert(1)"}""", "url")]
    [InlineData("""{"service": "link"}""", "url")]
    [InlineData("""{"service": "link", "url": "https://example.com", "src": "https://evil.test"}""", "src")]
    public void RejectsAnEmbedTheLinkDoesNotGive(string data, string field)
    {
        var result = Validate(data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == $"blocks[0].data.{field}");
    }

    [Fact]
    public void RejectsATooLongTitle()
    {
        var title = new string('a', BlockSchemas.EmbedTitleMaxLength + 1);
        var result = Validate($$"""{"service": "link", "url": "https://example.com", "title": "{{title}}"}""");

        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.title");
    }

    private BlockDocumentResult Validate(string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "e1", "type": "embed", "data": {{data}}}]}""").RootElement);
}

/// <summary><c>GET /api/v1/editor/embeds</c>: the happy path, access rights, an unsupported link and a validation error.</summary>
public sealed class EmbedApiTests(EditorApi api) : IClassFixture<EditorApi>
{
    private const string _account = "0193a6c4-0000-7000-8000-000000000001";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RecognisesALinkOfTheAllowList()
    {
        using var client = api.CreateClient();
        using var response = await client.SendAsync(Get("https://youtu.be/dQw4w9WgXcQ").As(_account), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("youtube", body.GetProperty("service").GetString());
        Assert.Equal("dQw4w9WgXcQ", body.GetProperty("id").GetString());
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", body.GetProperty("url").GetString());
    }

    [Fact]
    public async Task RequiresASignedInAccount()
    {
        using var client = api.CreateClient();
        using var response = await client.SendAsync(Get("https://youtu.be/dQw4w9WgXcQ"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AnswersUnsupportedForAnotherLink()
    {
        using var client = api.CreateClient();
        using var response = await client.SendAsync(Get("https://example.com/page").As(_account), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("embed_unsupported", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task RejectsWhatIsNotALink()
    {
        using var client = api.CreateClient();
        using var response = await client.SendAsync(Get("javascript:alert(1)").As(_account), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("validation_failed", problem.GetProperty("code").GetString());
    }

    private static HttpRequestMessage Get(string url) =>
        new(HttpMethod.Get, $"/api/v1/editor/embeds?url={Uri.EscapeDataString(url)}");
}
