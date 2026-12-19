using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Achievements.IntegrationTests;

/// <summary>E16-14b (ADR-0260): what an administrator may write into a rule, and how the journal words it.</summary>
public sealed class AdminAchievementRulesTests
{
    private static readonly AchievementRuleInput _valid = new(" Серия ", " Десять постов. ", 10, 20, true);

    [Fact]
    public void AnEditIsCheckedByField()
    {
        Assert.Empty(AdminAchievementEndpoints.Problems(_valid));
        Assert.Empty(AdminAchievementEndpoints.Problems(new AchievementRuleInput(
            new string('а', 100), new string('а', 300), 1_000_000, 999, false)));
        Assert.Equal(
            ["title", "description", "threshold", "position"],
            AdminAchievementEndpoints.Problems(new AchievementRuleInput(" ", null, 0, 0, true)).Keys);
        Assert.Equal(
            ["title", "description", "threshold", "position"],
            AdminAchievementEndpoints.Problems(new AchievementRuleInput(
                new string('а', 101), new string('а', 301), 1_000_001, 1000, true)).Keys);
    }

    [Theory]
    [InlineData("posts-3", "posts_published", true, true)]
    [InlineData("a1", "comments_written", true, true)]
    [InlineData("readers-5", "subscribers_gained", true, true)]
    [InlineData("Posts", "posts_published", false, true)]
    [InlineData("3-posts", "posts_published", false, true)]
    [InlineData("a", "posts_published", false, true)]
    [InlineData("posts-3\n", "posts_published", false, true)]
    [InlineData(null, null, false, false)]
    [InlineData("karma-10", "karma", true, false)]
    [InlineData("posts-3", "PostsPublished", true, false)]
    public void ANewRuleNeedsAPlainKeyAndAMetricThePlatformCounts(string? key, string? metric, bool keyFits, bool metricFits)
    {
        var problems = AdminAchievementEndpoints.Problems(new NewAchievementRuleInput(key, metric, "Три", "Три поста.", 3, 1, true));

        Assert.Equal(keyFits, !problems.ContainsKey("key"));
        Assert.Equal(metricFits, !problems.ContainsKey("metric"));
    }

    [Fact]
    public void AnEditSaysWhatChangedForTheJournalAndNothingWhenNothingDid()
    {
        var rule = new Achievement { Key = "k", Title = "Серия", Description = "Десять постов.", Threshold = 10, Position = 20 };

        Assert.Null(AdminAchievementEndpoints.ChangeOf(rule, _valid));
        Assert.Equal(
            "выключена, порог 10 → 5, место 20 → 1, название «Серия» → «Пять», описание «Десять постов.» → «Пять постов.»",
            AdminAchievementEndpoints.ChangeOf(rule, new AchievementRuleInput("Пять", "Пять постов.", 5, 1, false)));
    }
}

/// <summary>
/// E16-14b (ADR-0260) on a real database: an administrator lists, adds, edits and turns off the rules without a release;
/// those who earned an achievement keep it; every other role gets 403 and a guest 401.
/// </summary>
public sealed class AdminAchievementApiTests(AchievementsApi api) : IClassFixture<AchievementsApi>, IAsyncLifetime
{
    private const string _rules = "/api/v1/admin/achievements";

    private HttpClient _client = null!;
    private Guid _admin;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        await RestoreDefaultsAsync();
        _client = api.CreateClient();
        _admin = await SaveAccountAsync(1, Roles.Admin);
    }

    public async ValueTask DisposeAsync()
    {
        // The rules are reference data the reset keeps: every test starts from the starter set.
        await RestoreDefaultsAsync();
        _client.Dispose();
    }

    [Fact]
    public async Task AnAdminEditsARuleAndThoseWhoEarnedItKeepIt()
    {
        var holder = await SaveAccountAsync(2, null);
        await api.SaveAsync<AchievementsDbContext>(
            new AccountAchievement { AccountId = holder, AchievementKey = "posts-10", AwardedAt = api.Time.GetUtcNow() });

        var edited = await SendAsync(HttpMethod.Put, $"{_rules}/posts-10", _admin, new
        {
            title = " Двадцать постов ",
            description = "Опубликовал 20 постов.",
            threshold = 20,
            position = 5,
            enabled = false,
        });
        var list = await SendAsync(HttpMethod.Get, _rules, _admin);

        Assert.Equal(HttpStatusCode.OK, edited.Status);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Equal(Achievement.Defaults.Count, list.Body.GetArrayLength());
        var first = list.Body[0];
        Assert.Equal("posts-10", first.GetProperty("key").GetString());
        Assert.Equal("Двадцать постов", first.GetProperty("title").GetString());
        Assert.Equal("Опубликовал 20 постов.", first.GetProperty("description").GetString());
        Assert.Equal("posts_published", first.GetProperty("metric").GetString());
        Assert.Equal(20, first.GetProperty("threshold").GetInt32());
        Assert.False(first.GetProperty("enabled").GetBoolean());
        await using var scope = api.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AchievementsDbContext>().Awards
            .AnyAsync(w => w.AccountId == holder && w.AchievementKey == "posts-10", Ct));
    }

    [Fact]
    public async Task AnAdminAddsARuleOnceUnderItsKey()
    {
        var rule = new
        {
            key = "comments-10",
            metric = "comments_written",
            title = "Десять комментариев",
            description = "Написал 10 комментариев.",
            threshold = 10,
            position = 45,
            enabled = true,
        };

        var added = await SendAsync(HttpMethod.Post, _rules, _admin, rule);
        var again = await SendAsync(HttpMethod.Post, _rules, _admin, rule);

        Assert.Equal(HttpStatusCode.Created, added.Status);
        Assert.Equal("comments_written", added.Body.GetProperty("metric").GetString());
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal(AdminAchievementEndpoints.KeyTakenCode, again.Body.GetProperty("code").GetString());
        var list = await SendAsync(HttpMethod.Get, _rules, _admin);
        Assert.Equal(
            ["first-comment", "comments-10", "comments-100"],
            list.Body.EnumerateArray()
                .Where(r => r.GetProperty("metric").GetString() == "comments_written")
                .Select(r => r.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task ABadRuleAndAnUnknownKeyAreRefused()
    {
        var edit = await SendAsync(
            HttpMethod.Put, $"{_rules}/posts-10", _admin, new { title = "", description = "", threshold = 0, position = 0, enabled = true });
        var add = await SendAsync(HttpMethod.Post, _rules, _admin, new
        {
            key = "Bad key",
            metric = "karma",
            title = "Карма",
            description = "—",
            threshold = 1,
            position = 1,
            enabled = true,
        });
        var unknown = await SendAsync(
            HttpMethod.Put, $"{_rules}/no-such", _admin, new { title = "Нет", description = "Нет.", threshold = 1, position = 1, enabled = true });

        Assert.Equal(HttpStatusCode.BadRequest, edit.Status);
        Assert.Equal(
            ["title", "description", "threshold", "position"],
            edit.Body.GetProperty("errors").EnumerateObject().Select(e => e.Name));
        Assert.Equal(HttpStatusCode.BadRequest, add.Status);
        Assert.Equal(["key", "metric"], add.Body.GetProperty("errors").EnumerateObject().Select(e => e.Name));
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal(AdminAchievementEndpoints.RuleNotFoundCode, unknown.Body.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(Roles.User, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Moderator, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Editor, HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task OnlyAnAdminManagesTheRules(string? role, HttpStatusCode expected)
    {
        // Every account is a user without a granted role; no role at all here is a guest.
        Guid? caller = role is null ? null : await SaveAccountAsync(2, role == Roles.User ? null : role);
        var edit = new { title = "Чужая", description = "Чужая.", threshold = 1, position = 1, enabled = true };
        var add = new
        {
            key = "foreign",
            metric = "posts_published",
            title = "Чужая",
            description = "Чужая.",
            threshold = 1,
            position = 1,
            enabled = true,
        };

        Assert.Equal(expected, (await SendAsync(HttpMethod.Get, _rules, caller)).Status);
        Assert.Equal(expected, (await SendAsync(HttpMethod.Put, $"{_rules}/posts-10", caller, edit)).Status);
        Assert.Equal(expected, (await SendAsync(HttpMethod.Post, _rules, caller, add)).Status);
        var list = await SendAsync(HttpMethod.Get, _rules, _admin);
        Assert.DoesNotContain("Чужая", list.Body.EnumerateArray().Select(r => r.GetProperty("title").GetString()));
    }

    private async Task RestoreDefaultsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AchievementsDbContext>();
        await db.Achievements.ExecuteDeleteAsync(Ct);
        db.Achievements.AddRange(Achievement.Defaults);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Guid> SaveAccountAsync(int number, string? role)
    {
        var now = api.Time.GetUtcNow();
        var email = $"achievements-{number}@example.com";
        var account = new Account { Id = Guid.CreateVersion7(now.AddSeconds(number)), CreatedAt = now };
        account.ConfirmEmail(email, email, now);
        await api.SaveAsync<IdentityDbContext>(account);
        if (role is not null)
        {
            await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
            await connection.OpenAsync(Ct);
            await using var insert = new NpgsqlCommand(
                "INSERT INTO identity.account_roles (account_id, role, granted_at) VALUES (@a, @r, now())", connection);
            insert.Parameters.AddWithValue("a", account.Id);
            insert.Parameters.AddWithValue("r", role);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        return account.Id;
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
