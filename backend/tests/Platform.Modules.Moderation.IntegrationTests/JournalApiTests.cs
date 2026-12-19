using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Platform.Modules.Achievements.Contracts;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Reactions.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>E15-13 (ADR-0189) without a database: the checks of a request for the journal and the line of a directory.</summary>
public sealed class JournalRulesTests
{
    [Fact]
    public void AKnownActionAKindAndAPeriodMakeAFilter()
    {
        var from = new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.FromHours(3));
        var (filter, problems) = JournalSearch.Parse(
            null, null, null, null, " lifted ", " ban_general ", from, from.AddDays(1), 42, 500);

        Assert.Empty(problems);
        Assert.NotNull(filter);
        Assert.Equal(
            (JournalAction.Lifted, "ban_general", TimeSpan.Zero, 42L, ModerationEndpoints.MaxJournalLines),
            (filter.Action, filter.Kind, filter.From!.Value.Offset, filter.Before, filter.Limit));
        Assert.Equal(from, filter.From);
        Assert.Equal(JournalSearch.DefaultLimit, JournalSearch.Parse(null, null, null, null, null, null, null, null, null, null).Filter!.Limit);
        Assert.Equal(["applied", "lifted", "approved", "rejected", "hidden"], JournalSearch.ActionNames);
    }

    [Fact]
    public void AnUnknownActionALongKindAnInvertedPeriodAndABadCursorAreRefused()
    {
        var at = DateTimeOffset.UnixEpoch;
        var (filter, problems) = JournalSearch.Parse(
            null, null, null, null, "deleted", new string('k', 33), at, at, 0, null);

        Assert.Null(filter);
        Assert.Equal(["action", "before", "kind", "to"], problems.Keys.Order());
    }

    [Fact]
    public void AnEditOfTheDirectoryIsALineWithoutAnAuthor()
    {
        var admin = Guid.CreateVersion7();
        var at = DateTimeOffset.UnixEpoch;
        var line = JournalEntry.OfReactionSet(new ReactionSetEdited("like", admin, "выключена", at));

        Assert.Equal(
            (admin, JournalAction.Applied, "dictionary_entry", Guid.Empty, "reactions", "like: выключена", (Guid?)null),
            (line.ActorAccountId, line.Action, line.Kind, line.AuthorAccountId, line.Reason, line.Note, line.PostId));
    }

    [Fact]
    public void AnEditOfAnAchievementRuleIsALineOfItsOwnDirectoryAndALongNoteIsCut()
    {
        var admin = Guid.CreateVersion7();
        var line = JournalEntry.OfAchievementRule(
            new AchievementRuleEdited("posts-10", admin, new string('я', 2000), DateTimeOffset.UnixEpoch));

        Assert.Equal(
            (admin, "dictionary_entry", Guid.Empty, "achievements"),
            (line.ActorAccountId, line.Kind, line.AuthorAccountId, line.Reason));
        Assert.StartsWith("posts-10: яя", line.Note, StringComparison.Ordinal);
        Assert.Equal(ModerationDbContext.NoteMaxLength, line.Note!.Length);
    }
}

/// <summary>
/// E15-13 (FR-MOD, ADR-0189) on a real database: the journal of the moderators' actions is read by an admin only,
/// filtered by actor, action, kind and period, read page by page older than a line, refuses a bad filter and has no
/// address that changes it.
/// </summary>
public sealed class JournalApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private const string _journal = "/api/v1/moderation/journal";
    private HttpClient _client = null!;
    private Guid _admin;
    private Guid _moderator;
    private Guid _user;
    private DateTimeOffset _now;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _admin = await SaveAccountAsync(1, "journal-admin@example.com");
        _moderator = await SaveAccountAsync(2, "journal-moderator@example.com");
        _user = await SaveAccountAsync(3, "journal-user@example.com");
        await GrantAsync(_admin, Roles.Admin);
        await GrantAsync(_moderator, Roles.Moderator);
        _now = api.Time.GetUtcNow();
        var author = Guid.CreateVersion7(_now);
        var post = Guid.CreateVersion7(_now.AddSeconds(1));
        var topic = Guid.CreateVersion7(_now.AddSeconds(2));

        // Saved one by one, so the numbers of the lines follow the order of the actions.
        foreach (var line in new[]
        {
            JournalEntry.OfPurge(post, author, "spam", "Реклама", _admin, _now.AddDays(-3)),
            JournalEntry.OfSpamList(
                JournalEntry.SpamListEntryKind, JournalAction.Applied, "stop_phrases", "казино", null, _admin, _now.AddDays(-2)),
            JournalEntry.OfSpamList(
                JournalEntry.SpamListEntryKind, JournalAction.Lifted, "stop_phrases", "казино", null, _moderator, _now.AddDays(-1)),
            JournalEntry.OfTopicPin(post, author, topic, true, _moderator, _now.AddHours(-1)),
            JournalEntry.OfReactionSet(new ReactionSetEdited("like", _admin, "выключена", _now)),
        })
        {
            await api.SaveAsync<ModerationDbContext>(line);
        }
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task EveryLineSaysWhoDidWhatToWhatAndWhy()
    {
        var all = await ReadAsync(string.Empty);

        Assert.Equal(
            ["dictionary_entry", "topic_pin", "antispam_entry", "antispam_entry", "purge"],
            all.Select(l => l.GetProperty("kind").GetString()));
        Assert.All(all, l => Assert.NotEqual(Guid.Empty, l.GetProperty("actorAccountId").GetGuid()));
        Assert.Equal(("reactions", "like: выключена"), (
            all[0].GetProperty("reason").GetString(), all[0].GetProperty("note").GetString()));
        Assert.Equal(("spam", "Реклама"), (all[4].GetProperty("reason").GetString(), all[4].GetProperty("note").GetString()));
    }

    [Fact]
    public async Task TheJournalIsFilteredByActorActionKindAndPeriod()
    {
        Assert.Equal(
            ["topic_pin", "antispam_entry"],
            (await ReadAsync($"actorId={_moderator}")).Select(l => l.GetProperty("kind").GetString()));
        Assert.Equal(
            ["lifted"],
            (await ReadAsync("action=lifted&kind=antispam_entry")).Select(l => l.GetProperty("action").GetString()));
        Assert.Equal(2, (await ReadAsync("kind=antispam_entry")).Count);
        Assert.Equal(
            ["topic_pin", "antispam_entry"],
            (await ReadAsync($"from={Time(_now.AddDays(-1))}&to={Time(_now.AddMinutes(-1))}"))
                .Select(l => l.GetProperty("kind").GetString()));
        // A moment with an offset is the same moment.
        Assert.Single(await ReadAsync($"from={Time(_now.ToOffset(TimeSpan.FromHours(3)))}"));
        Assert.Empty(await ReadAsync($"actorId={_moderator}&kind=purge"));
    }

    [Fact]
    public async Task TheJournalIsReadPageByPageOlderThanTheLastLine()
    {
        var first = await ReadAsync("limit=2");
        var second = await ReadAsync($"limit=2&before={first[^1].GetProperty("id").GetInt64()}");
        var third = await ReadAsync($"limit=2&before={second[^1].GetProperty("id").GetInt64()}");

        Assert.Equal(
            ["dictionary_entry", "topic_pin", "antispam_entry", "antispam_entry", "purge"],
            first.Concat(second).Concat(third).Select(l => l.GetProperty("kind").GetString()));
        Assert.Empty(await ReadAsync($"before={third[^1].GetProperty("id").GetInt64()}"));
    }

    [Fact]
    public async Task ABadFilterIsRefused()
    {
        using var action = await SendAsync(HttpMethod.Get, _journal + "?action=deleted", _admin);
        Assert.Equal(HttpStatusCode.BadRequest, action.StatusCode);
        Assert.True((await action.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").TryGetProperty("action", out _));

        using var period = await SendAsync(
            HttpMethod.Get, $"{_journal}?from={Time(_now)}&to={Time(_now.AddDays(-1))}", _admin);
        Assert.Equal(HttpStatusCode.BadRequest, period.StatusCode);
        Assert.True((await period.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").TryGetProperty("to", out _));
    }

    [Fact]
    public async Task OnlyAnAdminReadsTheJournalAndNobodyChangesIt()
    {
        using (var guest = await SendAsync(HttpMethod.Get, _journal, null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        }

        foreach (var account in new[] { _moderator, _user })
        {
            using var refused = await SendAsync(HttpMethod.Get, _journal, account);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        // The journal has no address that writes, rewrites or deletes a line.
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            using var write = await SendAsync(method, _journal, _admin);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, write.StatusCode);
            var id = (await ReadAsync("limit=1"))[0].GetProperty("id").GetInt64();
            using var line = await SendAsync(method, $"{_journal}/{id}", _admin);
            Assert.Equal(HttpStatusCode.NotFound, line.StatusCode);
        }

        Assert.Equal(5, (await ReadAsync(string.Empty)).Count);
    }

    private static string Time(DateTimeOffset at) => Uri.EscapeDataString(at.ToString("O"));

    private async Task<List<JsonElement>> ReadAsync(string query)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{_journal}?{query}", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account)
    {
        using var request = new HttpRequestMessage(method, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
