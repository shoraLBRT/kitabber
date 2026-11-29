using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Platform.Modules.Identity;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E05-28, ADR-0153: a post with a table is stored with its cells cleaned as a paragraph's text and its heading flag;
/// a ragged table is refused with the path of the short row, and a guest saves nothing.
/// </summary>
public sealed class PostTableApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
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
    public async Task ATableIsStoredWithItsCellsCleaned()
    {
        var table = Table(true, [["<b>Город</b>", "Жители"], ["Казань<script>x</script>", "1,3 <i>млн</i>"]]);

        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(table), _author);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, _author);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var data = (await read.Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
        Assert.True(data.GetProperty("withHeadings").GetBoolean());
        var content = data.GetProperty("content");
        Assert.Equal("<b>Город</b>", content[0][0].GetString());
        Assert.Equal("Казань", content[1][0].GetString());
        Assert.Equal("1,3 <i>млн</i>", content[1][1].GetString());
    }

    [Fact]
    public async Task ARaggedTableIsRefused()
    {
        using var response = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", Input(Table(false, [["a", "b"], ["c"]])), _author);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("blocks[0].data.content[1]", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGuestCannotSaveAPost()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(Table(false, [["a"]])), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string Table(bool withHeadings, string[][] content) =>
        JsonSerializer.Serialize(new { id = "t1", type = "table", data = new { withHeadings, content } });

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
