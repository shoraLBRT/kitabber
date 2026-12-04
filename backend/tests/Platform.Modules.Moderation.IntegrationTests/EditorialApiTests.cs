using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E07-14 (FR-POST, ADR-0194) on a real database: only the editorial staff (and the admin above it) marks a post a
/// material of the platform and pins one post at the top of «Свежее» and «Популярное» until the pin is taken off; every
/// action is a line of the moderators' journal, and the staff's list shows the pinned post and the marked ones.
/// </summary>
public sealed class EditorialApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _editor;
    private Guid _admin;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "editorial-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "editorial-moderator@example.com");
        _editor = await SaveConfirmedAccountAsync(3, "editorial-editor@example.com");
        _admin = await SaveConfirmedAccountAsync(4, "editorial-admin@example.com");
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(_author, api.Time.GetUtcNow()));
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_editor, Roles.Editor);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AnEditorMarksAPostAMaterialOfThePlatformAndTakesTheMarkOffInTheJournal()
    {
        var id = await PublishedAsync();
        Assert.False((await ReadAsync(id)).GetProperty("editorial").GetBoolean());

        using (var mark = await SendAsync(HttpMethod.Put, EditorialPath(id), _editor))
        {
            Assert.Equal(HttpStatusCode.NoContent, mark.StatusCode);
        }

        Assert.True((await ReadAsync(id)).GetProperty("editorial").GetBoolean());
        Assert.True((await FreshAsync()).Single(i => PostId(i) == id).GetProperty("post").GetProperty("editorial")
            .GetBoolean());

        // Marking it again changes nothing and is not journaled twice.
        using (var again = await SendAsync(HttpMethod.Put, EditorialPath(id), _editor))
        {
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        }

        using (var unmark = await SendAsync(HttpMethod.Delete, EditorialPath(id), _admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, unmark.StatusCode);
        }

        Assert.False((await ReadAsync(id)).GetProperty("editorial").GetBoolean());
        var journal = await JournalAsync(id);
        Assert.Equal(
            [("lifted", _admin), ("applied", _editor)],
            journal.Select(e => (e.GetProperty("action").GetString(), e.GetProperty("actorAccountId").GetGuid())));
        Assert.All(journal, e =>
        {
            Assert.Equal("editorial", e.GetProperty("kind").GetString());
            Assert.Equal(_author, e.GetProperty("authorAccountId").GetGuid());
        });
    }

    [Fact]
    public async Task OnlyTheEditorialStaffMarksAndPins()
    {
        var id = await PublishedAsync();
        foreach (var path in new[] { EditorialPath(id), HomePinPath(id) })
        {
            using (var guest = await SendAsync(HttpMethod.Put, path, null))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
            }

            foreach (var account in new[] { _author, _moderator })
            {
                using var refused = await SendAsync(HttpMethod.Put, path, account);
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            }
        }

        using (var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/editorial", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        }

        var read = await ReadAsync(id);
        Assert.False(read.GetProperty("editorial").GetBoolean());
        Assert.False(read.GetProperty("homePinned").GetBoolean());
        Assert.Empty(await JournalAsync(id));
    }

    [Fact]
    public async Task APinnedPostLeadsTheMainFeedsUntilUnpinnedOneAtATime()
    {
        var first = await PublishedAsync();
        var second = await PublishedAsync();
        await PublishedAsync();

        using (var pin = await SendAsync(HttpMethod.Put, HomePinPath(first), _editor))
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        foreach (var feed in new[] { await FreshAsync(), await FeedAsync("popular"), await FreshAsync("&minRating=10") })
        {
            Assert.Equal(first, PostId(feed[0]));
            Assert.True(feed[0].GetProperty("pinned").GetBoolean());
            Assert.Single(feed, i => PostId(i) == first);
        }

        // A second page does not repeat it.
        var page = await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh?limit=1", Ct);
        var next = await _client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/feeds/fresh?limit=1&cursor={page.GetProperty("nextCursor").GetString()}", Ct);
        Assert.DoesNotContain(first, next.GetProperty("items").EnumerateArray().Select(PostId));

        // A new pin replaces the previous one.
        using (var other = await SendAsync(HttpMethod.Put, HomePinPath(second), _editor))
        {
            Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
        }

        Assert.False((await ReadAsync(first)).GetProperty("homePinned").GetBoolean());
        Assert.True((await ReadAsync(second)).GetProperty("homePinned").GetBoolean());
        var fresh = await FreshAsync();
        Assert.Equal(second, PostId(fresh[0]));
        Assert.Single(fresh, i => i.GetProperty("pinned").GetBoolean());

        using (var unpin = await SendAsync(HttpMethod.Delete, HomePinPath(second), _editor))
        {
            Assert.Equal(HttpStatusCode.NoContent, unpin.StatusCode);
        }

        Assert.All(await FreshAsync(), i => Assert.False(i.GetProperty("pinned").GetBoolean()));
        var journal = await JournalAsync(second);
        Assert.Equal(["lifted", "applied"], journal.Select(e => e.GetProperty("action").GetString()));
        Assert.All(journal, e => Assert.Equal("home_pin", e.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task OnlyAPublishedPostIsPinnedAndAPostTakenOffLosesThePin()
    {
        using (var missing = await SendAsync(HttpMethod.Put, HomePinPath(Guid.NewGuid()), _editor))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal("moderation.post_not_found", await CodeOf(missing));
        }

        var draft = await DraftAsync();
        using (var notPublished = await SendAsync(HttpMethod.Put, HomePinPath(draft), _editor))
        {
            Assert.Equal(HttpStatusCode.Conflict, notPublished.StatusCode);
            Assert.Equal("moderation.not_applicable", await CodeOf(notPublished));
        }

        // A draft is marked: the mark waits for it to be published.
        using (var marked = await SendAsync(HttpMethod.Put, EditorialPath(draft), _editor))
        {
            Assert.Equal(HttpStatusCode.NoContent, marked.StatusCode);
        }

        var id = await PublishedAsync();
        using (var pin = await SendAsync(HttpMethod.Put, HomePinPath(id), _editor))
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        using (var takeOff = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _author))
        {
            Assert.True(takeOff.IsSuccessStatusCode);
        }

        Assert.False((await ReadAsync(id)).GetProperty("homePinned").GetBoolean());
        Assert.All(await FreshAsync(), i => Assert.False(i.GetProperty("pinned").GetBoolean()));

        using (var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{id}", _author))
        {
            Assert.True(deleted.IsSuccessStatusCode);
        }

        using var gone = await SendAsync(HttpMethod.Put, EditorialPath(id), _editor);
        Assert.Equal(HttpStatusCode.Conflict, gone.StatusCode);
        Assert.Equal("moderation.post_deleted", await CodeOf(gone));
    }

    [Fact]
    public async Task TheStaffListShowsThePinnedPostFirstThenTheMarkedOnes()
    {
        var marked = await PublishedAsync();
        var pinned = await PublishedAsync();
        await PublishedAsync();
        (await SendAsync(HttpMethod.Put, EditorialPath(marked), _editor)).Dispose();
        (await SendAsync(HttpMethod.Put, HomePinPath(pinned), _editor)).Dispose();

        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/editorial", _editor);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToList();
        Assert.Equal([pinned, marked], list.Select(e => e.GetProperty("id").GetGuid()));
        Assert.Equal(JsonValueKind.Null, list[0].GetProperty("editorialAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, list[0].GetProperty("homePinnedAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, list[1].GetProperty("editorialAt").ValueKind);
        Assert.Equal("Пост", list[1].GetProperty("title").GetString());
        Assert.True(list[1].GetProperty("published").GetBoolean());
    }

    [Fact]
    public async Task TheWidgetShowsThePublishedMaterialsTheLatestMarkedFirstAndFollowsTheStaff()
    {
        // No materials: the list is empty, and the site shows no widget.
        Assert.Empty(await WidgetAsync());

        var older = await PublishedAsync();
        var newer = await PublishedAsync();
        var draft = await DraftAsync();
        await PublishedAsync();
        (await SendAsync(HttpMethod.Put, EditorialPath(older), _editor)).Dispose();
        api.Time.Advance(TimeSpan.FromMinutes(1));
        (await SendAsync(HttpMethod.Put, EditorialPath(newer), _editor)).Dispose();
        (await SendAsync(HttpMethod.Put, EditorialPath(draft), _editor)).Dispose();

        // A guest reads it; the draft waits for its publication, the unmarked post is not there.
        var shown = await WidgetAsync();
        Assert.Equal([newer, older], shown.Select(PostId));
        Assert.All(shown, i => Assert.True(i.GetProperty("post").GetProperty("editorial").GetBoolean()));
        Assert.Equal([newer], (await WidgetAsync("?limit=1")).Select(PostId));

        // The mark taken off in the admin panel takes the post out of the widget at once, past the cache.
        (await SendAsync(HttpMethod.Delete, EditorialPath(newer), _editor)).Dispose();
        Assert.Equal([older], (await WidgetAsync()).Select(PostId));

        // Taken off by its author, the post keeps its mark but leaves the widget.
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{older}/unpublish", _author)).Dispose();
        Assert.Empty(await WidgetAsync());
    }

    [Fact]
    public async Task TheWidgetLeavesOutWhatTheReaderHidAndRefusesAWrongLimit()
    {
        var hidden = await PublishedAsync();
        var kept = await PublishedAsync();
        (await SendAsync(HttpMethod.Put, EditorialPath(hidden), _editor)).Dispose();
        (await SendAsync(HttpMethod.Put, EditorialPath(kept), _editor)).Dispose();
        using (var hide = await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/hidden/posts/{hidden}", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, hide.StatusCode);
        }

        Assert.Equal([kept], (await WidgetAsync(account: _moderator)).Select(PostId));
        Assert.Equal(2, (await WidgetAsync()).Count);

        foreach (var limit in new[] { "0", "11" })
        {
            using var refused = await SendAsync(HttpMethod.Get, $"/api/v1/feeds/editorial?limit={limit}", null);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
    }

    private async Task<List<JsonElement>> WidgetAsync(string query = "", Guid? account = null)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/feeds/editorial{query}", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("posts").EnumerateArray()];
    }

    private static string EditorialPath(Guid post) => $"/api/v1/moderation/posts/{post}/editorial";

    private static string HomePinPath(Guid post) => $"/api/v1/moderation/posts/{post}/home-pin";

    private static Guid PostId(JsonElement item) => item.GetProperty("post").GetProperty("id").GetGuid();

    private Task<List<JsonElement>> FreshAsync(string query = "") => FeedAsync("fresh", query);

    private async Task<List<JsonElement>> FeedAsync(string feed, string query = "") =>
        [.. (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/feeds/{feed}?limit=20{query}", Ct))
            .GetProperty("items").EnumerateArray()];

    private async Task<List<JsonElement>> JournalAsync(Guid post)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/journal?postId={post}", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<JsonElement> ReadAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task GrantAsync(Guid account, string role)
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO identity.account_roles (account_id, role, granted_at) VALUES (@a, @r, now())", connection);
        insert.Parameters.AddWithValue("a", account);
        insert.Parameters.AddWithValue("r", role);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    private async Task<Guid> SaveConfirmedAccountAsync(int number, string email)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(number)),
            CreatedAt = api.Time.GetUtcNow(),
        };
        account.ConfirmEmail(email, email, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task<Guid> DraftAsync()
    {
        var input = $$"""{"blogId": null, "title": "Пост", "body": {{PostFactory.Body("Текст.")}}}""";
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> PublishedAsync()
    {
        var id = await DraftAsync();
        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        return id;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account, string? content = null)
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
}
