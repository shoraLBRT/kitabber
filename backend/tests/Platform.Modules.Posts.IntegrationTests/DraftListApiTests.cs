using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Seeding;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E04-11, ADR-0132: the section «Черновики» — <c>GET /api/v1/posts/drafts</c> lists only the signed-in author's own
/// drafts, last edited first, page by page; a guest is refused.
/// </summary>
public sealed class DraftListApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _body = """
        {"version": 1, "blocks": [
          {"id": "h", "type": "header", "data": {"text": "Про <b>кот</b>ов", "level": 2}},
          {"id": "p", "type": "paragraph", "data": {"text": "Первая<br>строка"}}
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
    public async Task AuthorSeesOnlyOwnDraftsLastEditedFirst()
    {
        var older = Draft(_author, "Старый");
        var newer = Draft(_author, "Новый");
        api.Time.Advance(TimeSpan.FromMinutes(1));
        // Editing the older draft moves it to the top: the section is in the order of the last edit.
        older.Edit(older.BlogId, "Старый, исправленный", _body, api.Time.GetUtcNow());
        var published = Draft(_author, "Опубликованный");
        published.Publish(api.Time.GetUtcNow());
        var deleted = Draft(_author, "Удалённый");
        deleted.Delete(api.Time.GetUtcNow());
        var strangers = Draft(_stranger, "Чужой");
        await api.SaveAsync<PostsDbContext>(older, newer, published, deleted, strangers);

        var page = await PageAsync(_author, string.Empty);

        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([older.Id, newer.Id], items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.DoesNotContain(items, i => i.GetProperty("id").GetGuid() == published.Id);
        Assert.DoesNotContain(items, i => i.GetProperty("id").GetGuid() == strangers.Id);
        Assert.Equal("Старый, исправленный", items[0].GetProperty("title").GetString());
        Assert.Equal("Про котов Первая строка", items[0].GetProperty("excerpt").GetString());
        Assert.Equal(older.UpdatedAt, items[0].GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(2, items[0].GetProperty("revision").GetInt32());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);

        var theirs = await PageAsync(_stranger, string.Empty);
        Assert.Equal([strangers.Id], theirs.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task PagesFollowTheCursorWithoutRepeats()
    {
        var saved = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var draft = Draft(_author, $"Черновик {i}");
            await api.SaveAsync<PostsDbContext>(draft);
            saved.Add(draft.Id);
            api.Time.Advance(TimeSpan.FromSeconds(1));
        }

        var seen = new List<Guid>();
        var query = "?limit=2";
        while (true)
        {
            var page = await PageAsync(_author, query);
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
            if (page.GetProperty("nextCursor").GetString() is not { } cursor)
            {
                break;
            }

            query = $"?limit=2&cursor={Uri.EscapeDataString(cursor)}";
        }

        Assert.Equal(Enumerable.Reverse(saved), seen);
    }

    [Fact]
    public async Task GuestIsRefused()
    {
        using var response = await _client.GetAsync("/api/v1/posts/drafts", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?cursor=not-a-cursor")]
    public async Task BadPageIsRefused(string query)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/posts/drafts{query}");
        request.As(_author.ToString("D"));

        using var response = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private Post Draft(Guid author, string title) =>
        Post.CreateDraft(author, new PostFactory(api.Data).Build().BlogId, title, _body, api.Time.GetUtcNow());

    private async Task<JsonElement> PageAsync(Guid account, string query)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/posts/drafts{query}");
        request.As(account.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
