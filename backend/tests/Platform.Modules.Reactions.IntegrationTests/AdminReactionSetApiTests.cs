using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Reactions.IntegrationTests;

/// <summary>E15-12 (ADR-0095, ADR-0176): the rules of an edit of the directory of reactions.</summary>
public sealed class AdminReactionSetRulesTests
{
    [Fact]
    public void ANameOfOneToFortyCharactersAndAPlaceFromOneToNinetyNineAreValid()
    {
        Assert.Empty(AdminReactionSetEndpoints.Problems(new ReactionSetEntryInput(" Ура ", 1, true)));
        Assert.Empty(AdminReactionSetEndpoints.Problems(new ReactionSetEntryInput(new string('а', 40), 99, false)));
        Assert.Equal(["title"], AdminReactionSetEndpoints.Problems(new ReactionSetEntryInput("  ", 1, true)).Keys);
        Assert.Equal(["title"], AdminReactionSetEndpoints.Problems(new ReactionSetEntryInput(new string('а', 41), 1, true)).Keys);
        Assert.Equal(["position"], AdminReactionSetEndpoints.Problems(new ReactionSetEntryInput("Ура", 0, true)).Keys);
        Assert.Equal(["position"], AdminReactionSetEndpoints.Problems(new ReactionSetEntryInput("Ура", 100, true)).Keys);
    }

    [Fact]
    public void AnEditSaysWhatChangedForTheJournalAndNothingWhenNothingDid()
    {
        Assert.Equal(
            "название «Нравится» → «Класс», место 1 → 3, выключена",
            AdminReactionSetEndpoints.ChangeOf("Нравится", 1, true, new ReactionSetEntryInput(" Класс ", 3, false)));
        Assert.Equal("включена", AdminReactionSetEndpoints.ChangeOf("Ура", 2, false, new ReactionSetEntryInput("Ура", 2, true)));
        Assert.Null(AdminReactionSetEndpoints.ChangeOf("Ура", 2, true, new ReactionSetEntryInput(" Ура ", 2, true)));
    }
}

/// <summary>
/// E15-12 (ADR-0095, ADR-0176) on a real database: an administrator renames, reorders and turns off reactions without a
/// deploy, and the set people get changes at once; a moderator may not.
/// </summary>
public sealed class AdminReactionSetApiTests(ReactionsApi api) : IClassFixture<ReactionsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _admin;
    private Guid _moderator;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        await RestoreDefaultsAsync();
        _client = api.CreateClient();
        _admin = await SaveAccountAsync(1, "dictionaries-admin@example.com");
        _moderator = await SaveAccountAsync(2, "dictionaries-moderator@example.com");
        await GrantAsync(_admin, Roles.Admin);
        await GrantAsync(_moderator, Roles.Moderator);
    }

    public async ValueTask DisposeAsync()
    {
        // The set is reference data the reset keeps: the other tests read the defaults.
        await RestoreDefaultsAsync();
        _client.Dispose();
    }

    [Fact]
    public async Task AnAdminEditsTheSetAndPeopleGetItAtOnce()
    {
        var renamed = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/dictionaries/reactions/heart", _admin, new { title = " Сердце ", position = 9, enabled = true });
        var off = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/dictionaries/reactions/sad", _admin, new { title = "Грустно", position = 7, enabled = false });

        Assert.Equal(HttpStatusCode.OK, renamed.Status);
        Assert.Equal("Сердце", renamed.Body.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, off.Status);
        var offered = await _client.GetFromJsonAsync<List<ReactionSetItem>>("/api/v1/reactions/set", Ct);
        Assert.NotNull(offered);
        Assert.Equal(["like", "smile", "clap", "idea", "wow", "heart"], offered.Select(i => i.Code));
        Assert.Equal("Сердце", offered[^1].Title);
        var all = await SendAsync(HttpMethod.Get, "/api/v1/admin/dictionaries/reactions", _admin);
        var sad = all.Body.EnumerateArray().Single(e => e.GetProperty("code").GetString() == "sad");
        Assert.False(sad.GetProperty("enabled").GetBoolean());
        Assert.True(sad.GetProperty("hasPicture").GetBoolean());
    }

    [Fact]
    public async Task TheLastOfferedReactionStaysAndABadEditIsRefused()
    {
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ReactionsDbContext>().ReactionSet
                .Where(e => e.Code != "like")
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.Enabled, false), Ct);
        }

        var last = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/dictionaries/reactions/like", _admin, new { title = "Нравится", position = 1, enabled = false });
        var invalid = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/dictionaries/reactions/like", _admin, new { title = "", position = 0, enabled = true });
        var missing = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/dictionaries/reactions/dislike", _admin, new { title = "Нет", position = 1, enabled = true });

        Assert.Equal(HttpStatusCode.Conflict, last.Status);
        Assert.Equal(AdminReactionSetEndpoints.LastEnabledCode, last.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, invalid.Status);
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
    }

    [Fact]
    public async Task OnlyAnAdminEditsTheSet()
    {
        var list = await SendAsync(HttpMethod.Get, "/api/v1/admin/dictionaries/reactions", _moderator);
        var edit = await SendAsync(
            HttpMethod.Put, "/api/v1/admin/dictionaries/reactions/like", _moderator, new { title = "Лайк", position = 1, enabled = true });
        var guest = await SendAsync(HttpMethod.Get, "/api/v1/admin/dictionaries/reactions", null);

        Assert.Equal(HttpStatusCode.Forbidden, list.Status);
        Assert.Equal(HttpStatusCode.Forbidden, edit.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.Status);
    }

    private async Task RestoreDefaultsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ReactionsDbContext>();
        foreach (var entry in ReactionSetEntry.Defaults)
        {
            await db.ReactionSet.Where(e => e.Code == entry.Code).ExecuteUpdateAsync(
                set => set.SetProperty(e => e.Title, entry.Title)
                    .SetProperty(e => e.Position, entry.Position)
                    .SetProperty(e => e.Enabled, true),
                Ct);
        }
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
