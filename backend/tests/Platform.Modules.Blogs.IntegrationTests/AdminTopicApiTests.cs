using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E15-12 (FR-MOD, ADR-0176) on a real database: an administrator hides, renames, merges a topic and gives it to another
/// owner; a moderator and a user may not.
/// </summary>
public sealed class AdminTopicApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _admin;
    private Guid _moderator;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _admin = await SaveAccountAsync(1, "topics-admin@example.com");
        _moderator = await SaveAccountAsync(2, "topics-moderator@example.com");
        await GrantAsync(_admin, Roles.Admin);
        await GrantAsync(_moderator, Roles.Moderator);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task OnlyAnAdminManagesTopics()
    {
        var (topic, owner) = await TopicAsync("Наука");

        foreach (var account in new Guid?[] { _moderator, owner, null })
        {
            var list = await SendAsync(HttpMethod.Get, "/api/v1/admin/topics", account);
            var hide = await SendAsync(HttpMethod.Put, $"/api/v1/admin/topics/{topic.Id}/visibility", account, new { hidden = true });
            Assert.Equal(account is null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, list.Status);
            Assert.Equal(account is null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, hide.Status);
        }

        var found = await SendAsync(HttpMethod.Get, "/api/v1/admin/topics?q=нау", _admin);
        Assert.Equal(HttpStatusCode.OK, found.Status);
        var item = Assert.Single(found.Body.GetProperty("items").EnumerateArray());
        Assert.Equal(topic.Id, item.GetProperty("id").GetGuid());
        Assert.Equal(owner, item.GetProperty("owner").GetProperty("accountId").GetGuid());
        Assert.False(item.GetProperty("hidden").GetBoolean());
    }

    [Fact]
    public async Task AHiddenTopicLeavesTheCatalogueAndItsPageUntilItIsShownAgain()
    {
        var (topic, _) = await TopicAsync("Кино");
        var (_, reader) = await PersonAsync("reader");

        var hidden = await SendAsync(HttpMethod.Put, $"/api/v1/admin/topics/{topic.Id}/visibility", _admin, new { hidden = true });

        Assert.Equal(HttpStatusCode.OK, hidden.Status);
        Assert.True(hidden.Body.GetProperty("hidden").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/profiles/{topic.Id}", null)).Status);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsync(HttpMethod.Get, $"/api/v1/profiles/by-nickname/{topic.Nickname}", reader)).Status);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsync(HttpMethod.Put, $"/api/v1/blogs/{topic.Id}/subscription", reader)).Status);
        Assert.DoesNotContain(topic.Id, await CatalogAsync());
        var card = await SendAsync(HttpMethod.Get, $"/api/v1/admin/topics/{topic.Id}", _admin);
        Assert.True(card.Body.GetProperty("hidden").GetBoolean());

        var shown = await SendAsync(HttpMethod.Put, $"/api/v1/admin/topics/{topic.Id}/visibility", _admin, new { hidden = false });

        Assert.False(shown.Body.GetProperty("hidden").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/profiles/{topic.Id}", null)).Status);
        Assert.Contains(topic.Id, await CatalogAsync());
    }

    [Fact]
    public async Task ARenamedTopicKeepsItsOldAddressAsARedirect()
    {
        var (topic, _) = await TopicAsync("Игры");
        var (other, _) = await TopicAsync("Спорт");
        var old = topic.Nickname!;

        var taken = await SendAsync(
            HttpMethod.Put, $"/api/v1/admin/topics/{topic.Id}/name", _admin, new { name = "Спорт", nickname = other.Nickname });
        var renamed = await SendAsync(
            HttpMethod.Put, $"/api/v1/admin/topics/{topic.Id}/name", _admin, new { name = "Видеоигры", nickname = "videogames" });

        Assert.Equal(HttpStatusCode.BadRequest, taken.Status);
        Assert.Equal(["name", "nickname"], ErrorFieldsOf(taken.Body));
        Assert.Equal(HttpStatusCode.OK, renamed.Status);
        Assert.Equal(("Видеоигры", "videogames"),
            (renamed.Body.GetProperty("name").GetString(), renamed.Body.GetProperty("nickname").GetString()));
        var byOld = await SendAsync(HttpMethod.Get, $"/api/v1/profiles/by-nickname/{old}", null);
        Assert.Equal(HttpStatusCode.OK, byOld.Status);
        Assert.Equal(topic.Id, byOld.Body.GetProperty("id").GetGuid());
        Assert.Equal("videogames", byOld.Body.GetProperty("nickname").GetString());
    }

    [Fact]
    public async Task AnAdminGivesATopicToAnotherOwnerWithoutConsent()
    {
        var (topic, owner) = await TopicAsync("Музыка");
        var (_, heir) = await PersonAsync("heir");
        var (_, offered) = await PersonAsync("offered");
        await SendAsync(HttpMethod.Put, $"/api/v1/topics/{topic.Id}/transfer", owner, new { nickname = "offered" });

        var missing = await SendAsync(HttpMethod.Put, $"/api/v1/admin/topics/{topic.Id}/owner", _admin, new { nickname = "nobody_here" });
        var changed = await SendAsync(HttpMethod.Put, $"/api/v1/admin/topics/{topic.Id}/owner", _admin, new { nickname = "@Heir" });

        Assert.Equal(HttpStatusCode.BadRequest, missing.Status);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.Equal(heir, changed.Body.GetProperty("owner").GetProperty("accountId").GetGuid());
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        Assert.Equal(heir, (await db.Subsites.AsNoTracking().SingleAsync(s => s.Id == topic.Id, Ct)).OwnerAccountId);
        Assert.False(await db.TopicTransferOffers.AnyAsync(o => o.SubsiteId == topic.Id, Ct));
        Assert.NotEqual(offered, heir);
    }

    [Fact]
    public async Task AMergedTopicHandsItsSubscribersAndAddressToTheOtherForGood()
    {
        var (from, _) = await TopicAsync("Котики");
        var (into, _) = await TopicAsync("Животные");
        var (_, both) = await PersonAsync("both");
        var (_, only) = await PersonAsync("only");
        await api.SaveAsync<BlogsDbContext>(
            Subscription.Create(both, from.Id, api.Time.GetUtcNow()),
            Subscription.Create(both, into.Id, api.Time.GetUtcNow()),
            Subscription.Create(only, from.Id, api.Time.GetUtcNow()));

        var self = await SendAsync(HttpMethod.Post, $"/api/v1/admin/topics/{from.Id}/merge", _admin, new { intoTopicId = from.Id });
        var merged = await SendAsync(HttpMethod.Post, $"/api/v1/admin/topics/{from.Id}/merge", _admin, new { intoTopicId = into.Id });

        Assert.Equal(HttpStatusCode.BadRequest, self.Status);
        Assert.Equal(HttpStatusCode.OK, merged.Status);
        Assert.Equal(into.Id, merged.Body.GetProperty("id").GetGuid());
        Assert.Equal(2, merged.Body.GetProperty("subscriberCount").GetInt32());
        var byId = await SendAsync(HttpMethod.Get, $"/api/v1/profiles/{from.Id}", null);
        Assert.Equal(into.Id, byId.Body.GetProperty("id").GetGuid());
        var byAddress = await SendAsync(HttpMethod.Get, $"/api/v1/profiles/by-nickname/{from.Nickname}", null);
        Assert.Equal(into.Id, byAddress.Body.GetProperty("id").GetGuid());
        var card = await SendAsync(HttpMethod.Get, $"/api/v1/admin/topics/{from.Id}", _admin);
        Assert.Equal(into.Id, card.Body.GetProperty("mergedIntoId").GetGuid());
        var again = await SendAsync(HttpMethod.Put, $"/api/v1/admin/topics/{from.Id}/visibility", _admin, new { hidden = false });
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal(AdminTopicEndpoints.TopicMergedCode, again.Body.GetProperty("code").GetString());
        Assert.DoesNotContain(from.Id, await CatalogAsync());
    }

    private async Task<List<Guid>> CatalogAsync()
    {
        var page = await _client.GetFromJsonAsync<JsonElement>("/api/v1/topics/catalog", Ct);
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    private async Task<(Subsite Topic, Guid Owner)> TopicAsync(string name)
    {
        var (_, owner) = await PersonAsync($"own{Guid.CreateVersion7().ToString("N")[^12..]}");
        var topic = Subsite.CreateTopic(name, $"t{Guid.CreateVersion7().ToString("N")[^12..]}", owner, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(topic);
        return (topic, owner);
    }

    private async Task<(Subsite Blog, Guid Account)> PersonAsync(string nickname)
    {
        var account = Guid.CreateVersion7();
        var blog = Subsite.CreatePersonal(account, api.Time.GetUtcNow());
        blog.SetNickname(nickname);
        await api.SaveAsync<BlogsDbContext>(blog);
        return (blog, account);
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

    private static string[] ErrorFieldsOf(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];
}
