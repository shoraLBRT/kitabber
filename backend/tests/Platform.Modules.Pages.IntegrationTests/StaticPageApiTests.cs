using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Pages.IntegrationTests;

/// <summary>The Api host on PostgreSQL and Redis in Testcontainers, signed in by the test scheme.</summary>
public sealed class PagesApi : IntegrationApiFactory
{
    public PagesApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services => services.AddTestAuthentication());
}

/// <summary>E15-15 (ADR-0178): the rules of a new text of a static page.</summary>
public sealed class StaticPageRulesTests
{
    [Fact]
    public void ATitleOfOneTo120AndATextOfOneTo50000CharactersAreValid()
    {
        Assert.Empty(StaticPageEndpoints.Problems(new StaticPageInput(" О нас ", "Текст", 0)));
        Assert.Empty(StaticPageEndpoints.Problems(new StaticPageInput(new string('а', 120), new string('б', 50_000), 3)));
        Assert.Equal(["title"], StaticPageEndpoints.Problems(new StaticPageInput("  ", "Текст", 0)).Keys);
        Assert.Equal(["title"], StaticPageEndpoints.Problems(new StaticPageInput(new string('а', 121), "Текст", 0)).Keys);
        Assert.Equal(["body"], StaticPageEndpoints.Problems(new StaticPageInput("О нас", " \r\n ", 0)).Keys);
        Assert.Equal(["body"], StaticPageEndpoints.Problems(new StaticPageInput("О нас", new string('б', 50_001), 0)).Keys);
        Assert.Equal(["revision"], StaticPageEndpoints.Problems(new StaticPageInput("О нас", "Текст", -1)).Keys);
    }

    [Fact]
    public void TheTextKeepsItsLinesWithUnixEndsAndNoSpaceAround() =>
        Assert.Equal("## Раз\n\nДва\n- три", StaticPageEndpoints.Normalize("\r\n ## Раз\r\n\r\nДва\r- три \n\n"));

    [Fact]
    public void TheCatalogHasTheFourPagesOfTheSpecAndOnlyTheRulesOfRecommendationsComeWithAText()
    {
        Assert.Equal(["about", "rules", "privacy", "recommendations"], StaticPageCatalog.All.Select(p => p.Slug));
        Assert.All(StaticPageCatalog.All, p => Assert.False(string.IsNullOrWhiteSpace(p.Text)));
        Assert.Equal(["recommendations"], StaticPageCatalog.All.Where(p => !p.Pending).Select(p => p.Slug));
        Assert.All(StaticPageCatalog.All, p =>
            Assert.Empty(StaticPageEndpoints.Problems(new StaticPageInput(p.Title, p.Text, 0))));
        Assert.Null(StaticPageCatalog.Find("terms"));
    }
}

/// <summary>
/// E15-15 (ADR-0178) on a real database: anyone reads a static page — its placeholder until a text is saved — and an
/// administrator saves a new text as the next revision, sees the history, and an edit from a stale revision is refused;
/// a moderator may not edit and a guest may not open the admin API.
/// </summary>
public sealed class StaticPageApiTests(PagesApi api) : IClassFixture<PagesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _admin;
    private Guid _moderator;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _admin = await SaveAccountAsync(1, "pages-admin@example.com");
        _moderator = await SaveAccountAsync(2, "pages-moderator@example.com");
        await GrantAsync(_admin, Roles.Admin);
        await GrantAsync(_moderator, Roles.Moderator);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AGuestReadsTheTextOfTheCatalogUntilOneIsSaved()
    {
        foreach (var page in StaticPageCatalog.All)
        {
            var view = await _client.GetFromJsonAsync<StaticPageView>($"/api/v1/pages/{page.Slug}", Ct);

            Assert.NotNull(view);
            Assert.Equal(new StaticPageView(page.Slug, page.Title, page.Text, 0, null, page.Pending), view);
        }
    }

    [Fact]
    public async Task TheRulesOfRecommendationsArePublishedAtOnceAndASavedTextReplacesThem()
    {
        var published = await _client.GetFromJsonAsync<StaticPageView>("/api/v1/pages/recommendations", Ct);
        Assert.False(published!.Placeholder);
        Assert.Contains("## Рекомендованные посты\n", published.Body, StringComparison.Ordinal);

        await SendAsync(
            HttpMethod.Put, "/api/v1/admin/pages/recommendations", _admin,
            new { title = "Наши правила", body = "Текст владельца.", revision = 0 });

        var saved = await _client.GetFromJsonAsync<StaticPageView>("/api/v1/pages/recommendations", Ct);
        Assert.Equal(("Наши правила", "Текст владельца.", 1), (saved!.Title, saved.Body, saved.Revision));
    }

    [Fact]
    public async Task AnAddressWithNoPageIsNotFound()
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "/api/v1/pages/terms", null);

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(StaticPageEndpoints.NotFoundCode, body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AnAdminSavesTextsThatPeopleGetAtOnceAndTheHistoryKeepsEachOne()
    {
        var first = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/pages/rules", _admin, new { title = " Правила ", body = "Раз\r\n\r\nДва", revision = 0 });
        api.Time.Advance(TimeSpan.FromMinutes(5));
        var second = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/pages/rules", _admin, new { title = "Правила сайта", body = "## Три", revision = 1 });

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        var shown = await _client.GetFromJsonAsync<StaticPageView>("/api/v1/pages/rules", Ct);
        Assert.Equal(new StaticPageView("rules", "Правила сайта", "## Три", 2, api.Time.GetUtcNow(), false), shown);

        var history = await SendAsync(HttpMethod.Get, "/api/v1/admin/pages/rules/revisions", _admin);
        Assert.Equal(HttpStatusCode.OK, history.Status);
        var revisions = history.Body.Deserialize<StaticPageRevisionView[]>(JsonSerializerOptions.Web)!;
        Assert.Equal([2, 1], revisions.Select(r => r.Number));
        Assert.Equal(["Правила сайта", "Правила"], revisions.Select(r => r.Title));
        Assert.Equal("Раз\n\nДва", revisions[1].Body);
        Assert.All(revisions, r => Assert.Equal(_admin, r.EditedBy));

        var list = await SendAsync(HttpMethod.Get, "/api/v1/admin/pages", _admin);
        var pages = list.Body.Deserialize<AdminStaticPageSummary[]>(JsonSerializerOptions.Web)!;
        Assert.Equal(StaticPageCatalog.All.Select(p => p.Slug), pages.Select(p => p.Slug));
        Assert.Equal(2, pages.Single(p => p.Slug == "rules").Revision);
        Assert.Equal(0, pages.Single(p => p.Slug == "about").Revision);
    }

    [Fact]
    public async Task AnEditFromAStaleRevisionIsAConflictAndChangesNothing()
    {
        await SendAsync(HttpMethod.Put, "/api/v1/admin/pages/about", _admin, new { title = "О проекте", body = "Раз", revision = 0 });

        var stale = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/pages/about", _admin, new { title = "О проекте", body = "Два", revision = 0 });

        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Equal(StaticPageEndpoints.RevisionConflictCode, stale.Body.GetProperty("code").GetString());
        var shown = await _client.GetFromJsonAsync<StaticPageView>("/api/v1/pages/about", Ct);
        Assert.Equal("Раз", shown!.Body);
    }

    [Fact]
    public async Task AnInvalidTextOrAnUnknownPageIsRefused()
    {
        var invalid = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/pages/privacy", _admin, new { title = "", body = "", revision = 0 });
        var unknown = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/pages/terms", _admin, new { title = "Т", body = "Т", revision = 0 });

        Assert.Equal(HttpStatusCode.BadRequest, invalid.Status);
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
    }

    [Fact]
    public async Task OnlyAnAdminEditsAndReadsTheHistory()
    {
        var byModerator = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/pages/rules", _moderator, new { title = "Т", body = "Т", revision = 0 });
        var listByModerator = await SendAsync(HttpMethod.Get, "/api/v1/admin/pages", _moderator);
        var byGuest = await SendAsync(HttpMethod.Get, "/api/v1/admin/pages/rules/revisions", null);

        Assert.Equal(HttpStatusCode.Forbidden, byModerator.Status);
        Assert.Equal(HttpStatusCode.Forbidden, listByModerator.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, byGuest.Status);
        var shown = await _client.GetFromJsonAsync<StaticPageView>("/api/v1/pages/rules", Ct);
        Assert.True(shown!.Placeholder);
    }

    private async Task<Guid> SaveAccountAsync(int number, string email)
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

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, Guid? account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}
