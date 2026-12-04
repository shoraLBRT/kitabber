using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-07 (FR-MOD, ADR-0191) on a real database: an admin blocks a post on a request of an authority with its ground;
/// the post answers 451 with a placeholder that names who asked to everyone, its author too, and leaves the feeds and
/// the search; the ground is written to the journal and told to the author; lifting brings the post back; the right is
/// an admin's, and a ground without who asked or the document is refused.
/// </summary>
public sealed class LegalBlockApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private const string _authority = "Роскомнадзор";
    private const string _document = "Требование № 123-45 от 01.12.2026";

    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _admin;
    private Guid _user;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "legal-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "legal-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(3, "legal-admin@example.com");
        _user = await SaveConfirmedAccountAsync(4, "legal-user@example.com");
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(_author, api.Time.GetUtcNow()));
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ABlockedPostAnswers451ToEveryoneAndLeavesTheFeedsAndTheSearchUntilLifted()
    {
        var id = await PublishedAsync();

        using (var put = await BlockAsync(id, _admin, _authority, _document, "  Решение суда  "))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
            var sanction = await put.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(("legal_block", "illegal", _authority, _document, "Решение суда"), (
                sanction.GetProperty("kind").GetString(),
                sanction.GetProperty("reason").GetString(),
                sanction.GetProperty("authority").GetString(),
                sanction.GetProperty("document").GetString(),
                sanction.GetProperty("note").GetString()));
        }

        foreach (var reader in new Guid?[] { null, _user, _author })
        {
            using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", reader);
            Assert.Equal(HttpStatusCode.UnavailableForLegalReasons, read.StatusCode);
            var problem = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal((PostEndpoints.LegalBlockCode, _authority), (
                problem.GetProperty("code").GetString(), problem.GetProperty("authority").GetString()));
            // The placeholder names who asked, not the document: that stays in the journal.
            Assert.DoesNotContain("123-45", await read.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(id, await FreshFeedAsync());
        Assert.Contains(id, await HiddenFromSearchAsync());
        using (var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/legal-blocks", _admin))
        {
            Assert.Equal(id, Assert.Single((await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray())
                .GetProperty("postId").GetGuid());
        }

        using (var again = await BlockAsync(id, _admin, _authority, _document))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }

        using (var lift = await SendAsync(HttpMethod.Delete, BlockPath(id), _admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        using (var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        Assert.Contains(id, await FreshFeedAsync());
        Assert.DoesNotContain(id, await HiddenFromSearchAsync());
        using (var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/legal-blocks", _admin))
        {
            Assert.Empty((await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray());
        }
    }

    [Fact]
    public async Task TheGroundIsWrittenToTheJournal()
    {
        var id = await PublishedAsync();
        (await BlockAsync(id, _admin, _authority, _document)).Dispose();
        (await SendAsync(HttpMethod.Delete, BlockPath(id), _admin)).Dispose();

        using var response = await SendAsync(
            HttpMethod.Get, $"/api/v1/moderation/journal?postId={id}&kind=legal_block", _admin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var journal = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToList();
        Assert.Equal(["lifted", "applied"], journal.Select(e => e.GetProperty("action").GetString()));
        var applied = journal[1];
        Assert.Equal((_admin, _author, "illegal", _authority, _document), (
            applied.GetProperty("actorAccountId").GetGuid(),
            applied.GetProperty("authorAccountId").GetGuid(),
            applied.GetProperty("reason").GetString(),
            applied.GetProperty("authority").GetString(),
            applied.GetProperty("document").GetString()));
    }

    [Fact]
    public async Task OnlyAnAdminBlocksAndLiftsAndListsTheBlocks()
    {
        var id = await PublishedAsync();

        foreach (var (account, status) in new[]
        {
            ((Guid?)null, HttpStatusCode.Unauthorized), (_user, HttpStatusCode.Forbidden),
            (_moderator, HttpStatusCode.Forbidden),
        })
        {
            using var put = await BlockAsync(id, account, _authority, _document);
            Assert.Equal(status, put.StatusCode);
            using var lift = await SendAsync(HttpMethod.Delete, BlockPath(id), account);
            Assert.Equal(status, lift.StatusCode);
            using var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/legal-blocks", account);
            Assert.Equal(status, list.StatusCode);
        }

        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var missing = await SendAsync(HttpMethod.Delete, BlockPath(id), _admin);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var none = await BlockAsync(Guid.CreateVersion7(), _admin, _authority, _document);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    [Fact]
    public async Task AGroundWithoutWhoAskedOrTheDocumentIsRefused()
    {
        var id = await PublishedAsync();

        using var response = await BlockAsync(id, _admin, "  ", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("authority", out _));
        Assert.True(errors.TryGetProperty("document", out _));
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task TheAuthorIsToldOfTheBlockWithItsGround()
    {
        var sanctioned = new ConcurrentQueue<PostSanctioned>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"legal-block-tests-{Guid.NewGuid():N}",
            (_, e) => e.Handler<PostSanctioned>(c =>
            {
                sanctioned.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            var id = await PublishedAsync();
            (await BlockAsync(id, _admin, _authority, _document)).Dispose();

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (sanctioned.IsEmpty && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }

            var put = Assert.Single(sanctioned);
            Assert.Equal(
                (id, _author, "legal_block", "Запрещённое законом", $"Требование: {_authority}, {_document}.", "3"),
                (put.PostId, put.AuthorAccountId, put.Kind, put.Reason, put.Note, put.Rule));
        }
        finally
        {
            await endpoint.StopAsync(Ct);
        }
    }

    private static string BlockPath(Guid post) => $"/api/v1/moderation/posts/{post}/legal-block";

    private async Task<HttpResponseMessage> BlockAsync(
        Guid post, Guid? by, string? authority, string? document, string? note = null) =>
        await SendAsync(HttpMethod.Post, BlockPath(post), by, JsonSerializer.Serialize(new { authority, document, note }));

    private async Task<IReadOnlyCollection<Guid>> HiddenFromSearchAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHeldContent>().HeldPostsAsync(Ct);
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

    private async Task<Guid> PublishedAsync()
    {
        var input = $$"""{"blogId": null, "title": "Пост", "body": {{PostFactory.Body("Текст.")}}}""";
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        return id;
    }

    private async Task<List<Guid>> FreshFeedAsync() =>
        [.. (await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh?limit=50", Ct)).GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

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
}
