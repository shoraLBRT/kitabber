using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Platform.Modules.Identity;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E05-27, ADR-0152: a post with footnotes is stored put right — the markers keep their ids alone, the entries follow
/// the order of their first markers, an unused entry and a marker without an entry go, the list is the last block — and
/// a document with two lists of footnotes is refused.
/// </summary>
public sealed class PostFootnoteApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string A = "0198c0de-1111-7222-8333-944455556661";
    private const string B = "0198c0de-1111-7222-8333-944455556662";
    private const string C = "0198c0de-1111-7222-8333-944455556663";

    private HttpClient _client = null!;
    private Guid _author;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var account = new Account { Id = Guid.CreateVersion7(api.Time.GetUtcNow()), CreatedAt = api.Time.GetUtcNow() };
        account.ConfirmEmail("author@example.com", "author@example.com", api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        _author = account.Id;
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task FootnotesAreStoredPutRight()
    {
        var notes = Notes(
            new { id = A, text = "Первая", url = "https://example.test/a" },
            new { id = B, text = "<b>Вторая</b><script>x</script>", url = "" },
            new { id = C, text = "Ничья", url = "" });
        var paragraph = Paragraph($"Раз<sup data-footnote=\"{B}\">[1]</sup>, два<sup data-footnote=\"{A}\"></sup>, "
            + "три<sup data-footnote=\"0198c0de-1111-7222-8333-944455556669\"></sup>.");

        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(notes, paragraph), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, _author);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var blocks = (await read.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("body").GetProperty("blocks");
        Assert.Equal(2, blocks.GetArrayLength());
        Assert.Equal($"Раз<sup data-footnote=\"{B}\"></sup>, два<sup data-footnote=\"{A}\"></sup>, три.",
            blocks[0].GetProperty("data").GetProperty("text").GetString());
        Assert.Equal("footnotes", blocks[1].GetProperty("type").GetString());
        var items = blocks[1].GetProperty("data").GetProperty("items");
        Assert.Equal([B, A], items.EnumerateArray().Select(i => i.GetProperty("id").GetString()));
        Assert.Equal("<b>Вторая</b>", items[0].GetProperty("text").GetString());
        Assert.Equal("https://example.test/a", items[1].GetProperty("url").GetString());
    }

    [Fact]
    public async Task TwoListsOfFootnotesAreRefused()
    {
        var paragraph = Paragraph($"x<sup data-footnote=\"{A}\"></sup>");
        var first = Notes(new { id = A, text = "a", url = "" });
        var second = Notes(new { id = B, text = "b", url = "" }).Replace("\"n1\"", "\"n2\"", StringComparison.Ordinal);

        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(paragraph, first, second), _author);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("blocks[2].type", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGuestCannotSaveAPost()
    {
        using var response = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(Notes(new { id = A, text = "a", url = "" })), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string Paragraph(string text) =>
        JsonSerializer.Serialize(new { id = "p1", type = "paragraph", data = new { text } });

    private static string Notes(params object[] items) =>
        JsonSerializer.Serialize(new { id = "n1", type = "footnotes", data = new { items } });

    private static string Input(params string[] blocks) =>
        $$$"""{"blogId": null, "title": "Пост", "body": {"version": 1, "blocks": [{{{string.Join(", ", blocks)}}}]}}""";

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
