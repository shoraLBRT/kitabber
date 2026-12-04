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
/// E15-21 (FR-MOD, ADR-0192) on a real database: the author appeals a sanction of their post or their ban once; the
/// appeal goes to a moderator other than the one who decided, whose outcome is final: overturned lifts the decision,
/// upheld leaves it; the author is told through an event and the journal keeps the decision. A legal block is not
/// appealed.
/// </summary>
public sealed class AppealApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private const string _appeals = "/api/v1/moderation/appeals";

    private HttpClient _client = null!;
    private Guid _author;
    private Guid _first;
    private Guid _second;
    private Guid _admin;
    private Guid _user;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "appeal-author@example.com");
        _first = await SaveConfirmedAccountAsync(2, "appeal-first@example.com");
        _second = await SaveConfirmedAccountAsync(3, "appeal-second@example.com");
        _admin = await SaveConfirmedAccountAsync(4, "appeal-admin@example.com");
        _user = await SaveConfirmedAccountAsync(5, "appeal-user@example.com");
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(_author, api.Time.GetUtcNow()));
        await GrantAsync(_first, Roles.Moderator);
        await GrantAsync(_second, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AnAppealGoesToAnotherModeratorWhoseOverturnLiftsTheSanctionForGood()
    {
        var post = await PublishedAsync();
        using (var put = await SendAsync(
                   HttpMethod.Post, $"/api/v1/moderation/posts/{post}/sanctions/unpublishing", _first,
                   """{"reason": "spam", "note": "Реклама"}"""))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        }

        var mine = Assert.Single(await MineAsync(_author));
        Assert.Equal(("sanction", "unpublishing", post, JsonValueKind.Null), (
            mine.GetProperty("subject").GetString(), mine.GetProperty("kind").GetString(),
            mine.GetProperty("postId").GetGuid(), mine.GetProperty("appeal").ValueKind));
        Assert.Equal(("Спам и обман", "4"), (mine.GetProperty("reasonTitle").GetString(), mine.GetProperty("rule").GetString()));
        var sanction = mine.GetProperty("subjectId").GetGuid();

        Guid appeal;
        using (var filed = await FileAsync(_author, "sanction", sanction, "  Это не реклама, а обзор  "))
        {
            Assert.Equal(HttpStatusCode.Created, filed.StatusCode);
            var view = await filed.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal("Это не реклама, а обзор", view.GetProperty("text").GetString());
            appeal = view.GetProperty("id").GetGuid();
        }

        using (var again = await FileAsync(_author, "sanction", sanction, "Ещё раз"))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Equal(AppealEndpoints.AlreadyFiledCode, await CodeAsync(again));
        }

        // The moderator who decided neither sees the appeal nor decides it.
        Assert.Empty(await QueueAsync(_first));
        using (var own = await DecideAsync(appeal, _first, "overturned"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
            Assert.Equal(AppealEndpoints.OwnDecisionCode, await CodeAsync(own));
        }

        var queued = Assert.Single(await QueueAsync(_second));
        Assert.Equal((appeal, "Реклама", _author), (
            queued.GetProperty("id").GetGuid(), queued.GetProperty("note").GetString(),
            queued.GetProperty("authorAccountId").GetGuid()));

        using (var decided = await DecideAsync(appeal, _second, "overturned", "Ошиблись, простите"))
        {
            Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
            Assert.Equal("overturned", (await decided.Content.ReadFromJsonAsync<JsonElement>(Ct))
                .GetProperty("outcome").GetString());
        }

        using (var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}", null))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        Assert.Empty(await MineAsync(_author));
        Assert.Empty(await QueueAsync(_second));
        using (var final = await DecideAsync(appeal, _admin, "upheld"))
        {
            Assert.Equal(HttpStatusCode.Conflict, final.StatusCode);
        }

        using var journal = await SendAsync(
            HttpMethod.Get, $"/api/v1/moderation/journal?postId={post}&kind=appeal", _admin);
        var line = Assert.Single((await journal.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray());
        Assert.Equal(("approved", _second, _author, sanction, "Ошиблись, простите"), (
            line.GetProperty("action").GetString(), line.GetProperty("actorAccountId").GetGuid(),
            line.GetProperty("authorAccountId").GetGuid(), line.GetProperty("sanctionId").GetGuid(),
            line.GetProperty("note").GetString()));
    }

    [Fact]
    public async Task ABannedAccountAppealsItsBanAndIsToldTheOutcome()
    {
        var decisions = new ConcurrentQueue<AppealDecided>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"appeal-tests-{Guid.NewGuid():N}",
            (_, e) => e.Handler<AppealDecided>(c =>
            {
                decisions.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            using (var ban = await SendAsync(
                       HttpMethod.Put, $"/api/v1/moderation/accounts/{_author}/bans/general", _first,
                       """{"reason": "abuse", "until": null}"""))
            {
                Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
            }

            var mine = Assert.Single(await MineAsync(_author));
            Assert.Equal(("ban", "general"), (mine.GetProperty("subject").GetString(), mine.GetProperty("kind").GetString()));
            Guid appeal;
            using (var filed = await FileAsync(_author, "ban", mine.GetProperty("subjectId").GetGuid(), "Я не оскорблял"))
            {
                Assert.Equal(HttpStatusCode.Created, filed.StatusCode);
                appeal = (await filed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            }

            using (var decided = await DecideAsync(appeal, _second, "upheld", "Оскорбления в трёх комментариях"))
            {
                Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
            }

            // Upheld: the ban holds, and the author sees the outcome by it.
            var after = Assert.Single(await MineAsync(_author));
            Assert.Equal("upheld", after.GetProperty("appeal").GetProperty("outcome").GetString());
            using (var restrictions = await SendAsync(HttpMethod.Get, "/api/v1/moderation/me/restrictions", _author))
            {
                Assert.Single((await restrictions.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray());
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (decisions.IsEmpty && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }

            var told = Assert.Single(decisions);
            Assert.Equal((appeal, _author, "ban", "general", false, "Оскорбления в трёх комментариях"), (
                told.AppealId, told.AuthorAccountId, told.Subject, told.Kind, told.Overturned, told.Answer));
        }
        finally
        {
            await endpoint.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task AnOverturnedBanIsLifted()
    {
        (await SendAsync(
            HttpMethod.Put, $"/api/v1/moderation/accounts/{_author}/bans/general", _first,
            """{"reason": "spam", "until": null}""")).Dispose();

        var ban = Assert.Single(await MineAsync(_author)).GetProperty("subjectId").GetGuid();
        using var filed = await FileAsync(_author, "ban", ban, "Это был не спам");
        var appeal = (await filed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using var decided = await DecideAsync(appeal, _second, "overturned");

        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        using var restrictions = await SendAsync(HttpMethod.Get, "/api/v1/moderation/me/restrictions", _author);
        Assert.Empty((await restrictions.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray());
        Assert.Empty(await MineAsync(_author));
    }

    [Fact]
    public async Task ALegalBlockAnotherOnesSanctionAndAnEmptyAppealAreRefusedAndTheQueueIsTheModerators()
    {
        var post = await PublishedAsync();
        (await SendAsync(
            HttpMethod.Post, $"/api/v1/moderation/posts/{post}/legal-block", _admin,
            """{"authority": "Суд", "document": "Решение № 1"}""")).Dispose();

        // A legal block is not on the author's page of appeals, and appealing it by its id is refused.
        Assert.Empty(await MineAsync(_author));
        var block = await LegalBlockIdAsync(post);
        using (var legal = await FileAsync(_author, "sanction", block, "Не согласен"))
        {
            Assert.Equal(HttpStatusCode.Conflict, legal.StatusCode);
            Assert.Equal(AppealEndpoints.NotAppealableCode, await CodeAsync(legal));
        }

        using (var other = await FileAsync(_user, "sanction", block, "Не мой пост"))
        {
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        }

        using (var empty = await FileAsync(_author, "warning", block, "   "))
        {
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
            var errors = (await empty.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.True(errors.TryGetProperty("subject", out _));
            Assert.True(errors.TryGetProperty("text", out _));
        }

        using (var anonymous = await FileAsync(null, "sanction", block, "Текст"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        foreach (var (account, status) in new[]
                 {
                     ((Guid?)null, HttpStatusCode.Unauthorized), (_user, HttpStatusCode.Forbidden),
                 })
        {
            using var queue = await SendAsync(HttpMethod.Get, _appeals, account);
            Assert.Equal(status, queue.StatusCode);
            using var decide = await DecideAsync(Guid.CreateVersion7(), account, "upheld");
            Assert.Equal(status, decide.StatusCode);
        }

        using var missing = await DecideAsync(Guid.CreateVersion7(), _second, "upheld");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var unknown = await DecideAsync(Guid.CreateVersion7(), _second, "maybe");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    private async Task<Guid> LegalBlockIdAsync(Guid post)
    {
        using var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/legal-blocks", _admin);
        return (await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()
            .Single(b => b.GetProperty("postId").GetGuid() == post).GetProperty("id").GetGuid();
    }

    private async Task<List<JsonElement>> MineAsync(Guid account)
    {
        using var response = await SendAsync(HttpMethod.Get, _appeals + "/mine", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<List<JsonElement>> QueueAsync(Guid moderator)
    {
        using var response = await SendAsync(HttpMethod.Get, _appeals, moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<HttpResponseMessage> FileAsync(Guid? by, string subject, Guid subjectId, string text) =>
        await SendAsync(HttpMethod.Post, _appeals, by, JsonSerializer.Serialize(new { subject, subjectId, text }));

    private async Task<HttpResponseMessage> DecideAsync(Guid appeal, Guid? by, string outcome, string? answer = null) =>
        await SendAsync(
            HttpMethod.Post, $"{_appeals}/{appeal}/decision", by, JsonSerializer.Serialize(new { outcome, answer }));

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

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
