using System.Globalization;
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
/// E15-14 (FR-MOD, ADR-0199) on a real database: an admin reads the platform's metrics over a period of days — the
/// registrations, the posts, the review queue's load and the moderation's reaction time — counted by each module over
/// its own data; a moderator and a user are refused, and a wrong period is a validation error.
/// </summary>
public sealed class PlatformMetricsApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _admin;
    private DateOnly _firstDay;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();

        // Each test starts at 09:00 of a new UTC day, so the days of the events are known.
        _firstDay = DateOnly.FromDateTime(api.Time.GetUtcNow().UtcDateTime).AddDays(1);
        api.Time.SetUtcNow(new DateTimeOffset(_firstDay.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero));
        _author = await SaveConfirmedAccountAsync(1, "metrics-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "metrics-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(3, "metrics-admin@example.com");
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
    public async Task AnAdminReadsTheMetricsOfAPeriodInTotalAndByDay()
    {
        var day1 = _firstDay;
        var day2 = day1.AddDays(1);
        var day3 = day2.AddDays(1);

        // Day 2: one more account, one ordinary post and two posts the stop word sends to the review queue.
        api.Time.Advance(TimeSpan.FromDays(1));
        await SaveConfirmedAccountAsync(4, "metrics-newcomer@example.com");
        await PublishAsync("Обычный пост", "Просто текст.");
        using (var word = await SendAsync(
            HttpMethod.Post, "/api/v1/moderation/antispam/stop_word/entries", _admin, """{"value": "казино"}"""))
        {
            Assert.Equal(HttpStatusCode.Created, word.StatusCode);
        }

        await PublishAsync("Казино 1", "Заходите в казино.");
        await PublishAsync("Казино 2", "Снова казино.");
        var queue = await QueueAsync();
        Assert.Equal(2, queue.Count);

        // Day 3: the moderator decides them in 24 and 26 hours.
        api.Time.Advance(TimeSpan.FromDays(1));
        await DecideAsync(queue[0], "approve");
        api.Time.Advance(TimeSpan.FromHours(2));
        await DecideAsync(queue[1], "reject");

        var metrics = await MetricsAsync($"?from={Iso(day1)}&to={Iso(day3)}");
        Assert.Equal(Iso(day1), metrics.GetProperty("from").GetString());
        Assert.Equal(Iso(day3), metrics.GetProperty("to").GetString());
        Assert.Equal(4, metrics.GetProperty("registrations").GetInt32());
        Assert.Equal(3, metrics.GetProperty("posts").GetInt32());
        Assert.Equal(2, metrics.GetProperty("queued").GetInt32());
        Assert.Equal(2, metrics.GetProperty("decided").GetInt32());
        Assert.Equal(25 * 3600L, metrics.GetProperty("averageDecisionSeconds").GetInt64());
        Assert.Equal(25 * 3600L, metrics.GetProperty("medianDecisionSeconds").GetInt64());
        Assert.Equal(
            [(Iso(day1), 3, 0, 0, 0), (Iso(day2), 1, 3, 2, 0), (Iso(day3), 0, 0, 0, 2)],
            metrics.GetProperty("days").EnumerateArray().Select(d => (
                d.GetProperty("date").GetString(),
                d.GetProperty("registrations").GetInt32(),
                d.GetProperty("posts").GetInt32(),
                d.GetProperty("queued").GetInt32(),
                d.GetProperty("decided").GetInt32())).ToList());

        // A period of its own: the last day only has the decisions and their time.
        var lastDay = await MetricsAsync($"?from={Iso(day3)}&to={Iso(day3)}");
        Assert.Equal((0, 0, 0, 2, 25 * 3600L), (
            lastDay.GetProperty("registrations").GetInt32(), lastDay.GetProperty("posts").GetInt32(),
            lastDay.GetProperty("queued").GetInt32(), lastDay.GetProperty("decided").GetInt32(),
            lastDay.GetProperty("averageDecisionSeconds").GetInt64()));

        // The first day: no decisions, so no reaction time.
        var quiet = await MetricsAsync($"?from={Iso(day1)}&to={Iso(day1)}");
        Assert.Equal(JsonValueKind.Null, quiet.GetProperty("averageDecisionSeconds").ValueKind);
        Assert.Equal(JsonValueKind.Null, quiet.GetProperty("medianDecisionSeconds").ValueKind);

        // Without a period: the last 30 days up to today.
        var recent = await MetricsAsync(string.Empty);
        Assert.Equal(Iso(day3), recent.GetProperty("to").GetString());
        Assert.Equal(Iso(day3.AddDays(-29)), recent.GetProperty("from").GetString());
        Assert.Equal(30, recent.GetProperty("days").GetArrayLength());
        Assert.Equal(4, recent.GetProperty("registrations").GetInt32());
    }

    [Fact]
    public async Task OnlyAnAdminReadsTheMetricsAndAWrongPeriodIsRefused()
    {
        using (var guest = await SendAsync(HttpMethod.Get, "/api/v1/admin/metrics", null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        }

        foreach (var account in new[] { _author, _moderator })
        {
            using var refused = await SendAsync(HttpMethod.Get, "/api/v1/admin/metrics", account);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        var day = _firstDay;
        foreach (var (query, field) in new[]
        {
            ($"?from={Iso(day)}&to={Iso(day.AddDays(-1))}", "from"),
            ($"?from={Iso(day.AddDays(-366))}&to={Iso(day)}", "to"),
        })
        {
            using var invalid = await SendAsync(HttpMethod.Get, "/api/v1/admin/metrics" + query, _admin);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var errors = (await invalid.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.True(errors.TryGetProperty(field, out _), $"{query} names {field}");
        }

        using (var malformed = await SendAsync(HttpMethod.Get, "/api/v1/admin/metrics?from=вчера", _admin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        }

        // The longest period is a year of 366 days.
        var year = await MetricsAsync($"?from={Iso(day.AddDays(-365))}&to={Iso(day)}");
        Assert.Equal(366, year.GetProperty("days").GetArrayLength());
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<JsonElement> MetricsAsync(string query)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/admin/metrics" + query, _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<List<JsonElement>> QueueAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review", _moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()];
    }

    private async Task DecideAsync(JsonElement item, string decision)
    {
        using var response = await SendAsync(
            HttpMethod.Post, $"/api/v1/moderation/review/{item.GetProperty("id").GetGuid()}/{decision}", _moderator);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task PublishAsync(string title, string text)
    {
        var input = JsonSerializer.Serialize(new { title, body = JsonDocument.Parse(PostFactory.Body(text)).RootElement });
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);
        Assert.True(published.IsSuccessStatusCode, $"publishing answered {published.StatusCode}");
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
