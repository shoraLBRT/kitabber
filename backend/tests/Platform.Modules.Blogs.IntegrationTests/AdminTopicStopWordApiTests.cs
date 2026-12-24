using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>E15-12b (#544, ADR-0176): what an administrator may add to the stop list of topic names and addresses.</summary>
public sealed class AdminTopicStopWordRulesTests
{
    [Theory]
    [InlineData(" Ёлка ", "елка")]
    [InlineData("OFFICIAL", "official")]
    [InlineData("админ*", "админ")]
    [InlineData("18", "18")]
    public void AWordIsKeptInTheFormItIsComparedIn(string input, string word) =>
        Assert.Equal(word, AdminTopicStopWordEndpoints.Read(input));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("*")]
    [InlineData("я")]
    [InlineData("два слова")]
    [InlineData("site_admin")]
    [InlineData("абвгдежзийклмнопрстуфхцчшщъыьэюяа")]
    public void AnythingButOneWordOfTwoToThirtyTwoCharactersIsRefused(string? input) =>
        Assert.Null(AdminTopicStopWordEndpoints.Read(input));

    [Fact]
    public void AnEntryOfTheSettingThatNoWordStartsWithIsNotAWordOfTheList()
    {
        Assert.True(TopicCreationRules.CanMatch("я"));
        Assert.True(TopicCreationRules.CanMatch(new string('a', TopicCreationRules.StopWordMaxLength)));
        Assert.False(TopicCreationRules.CanMatch(new string('a', TopicCreationRules.StopWordMaxLength + 1)));
        Assert.False(TopicCreationRules.CanMatch("два слова"));
        Assert.False(TopicCreationRules.CanMatch(string.Empty));
    }
}

/// <summary>
/// E15-12b (#544, ADR-0176) on a real database, with «official,официальн» in the setting: an administrator edits the stop
/// list without a deploy, the names and addresses chosen next follow it, and the setting is taken once; a moderator may not.
/// </summary>
public sealed class AdminTopicStopWordApiTests(TopicCreateApi api) : IClassFixture<TopicCreateApi>, IAsyncLifetime
{
    private const string _path = "/api/v1/admin/dictionaries/topic-stop-words";
    private HttpClient _client = null!;
    private Guid _admin;
    private Guid _moderator;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _admin = await SaveAccountAsync(1, "stop-words-admin@example.com");
        _moderator = await SaveAccountAsync(2, "stop-words-moderator@example.com");
        await GrantAsync(_admin, Roles.Admin);
        await GrantAsync(_moderator, Roles.Moderator);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AnAddedWordRefusesTheNextTopicAndNicknameAndLeavesTheOldTopicAlone()
    {
        var old = await SendAsync(HttpMethod.Post, "/api/v1/topics", _admin, new { name = "Казино", nickname = "kazino" });
        Assert.Equal(HttpStatusCode.Created, old.Status);
        await using var probe = await StopWordProbe.StartAsync(api.Services);

        var name = await SendAsync(HttpMethod.Post, _path, _admin, new { word = " КАЗИНО " });
        var address = await SendAsync(HttpMethod.Post, _path, _admin, new { word = "kazino" });

        Assert.Equal(HttpStatusCode.Created, name.Status);
        Assert.Equal("казино", name.Body.GetProperty("word").GetString());
        Assert.Equal(HttpStatusCode.Created, address.Status);
        Assert.Equal(["kazino", "official", "казино", "официальн"], await ListAsync());
        var topic = await SendAsync(
            HttpMethod.Post, "/api/v1/topics", _admin, new { name = "Казино онлайн", nickname = "kazino_online" });
        Assert.Equal(HttpStatusCode.BadRequest, topic.Status);
        Assert.Equal(["name", "nickname"], ErrorFieldsOf(topic.Body));
        var check = await SendAsync(HttpMethod.Get, "/api/v1/profiles/me/nickname/check?nickname=kazino777", _admin);
        Assert.Equal(HttpStatusCode.OK, check.Status);
        Assert.False(check.Body.GetProperty("available").GetBoolean());
        var kept = await SendAsync(HttpMethod.Get, "/api/v1/profiles/by-nickname/kazino", null);
        Assert.Equal("Казино", kept.Body.GetProperty("name").GetString());
        var edited = await probe.WaitForAsync("казино");
        Assert.Equal((_admin, "добавлено"), (edited.ActorAccountId, edited.Note));
    }

    [Fact]
    public async Task ARemovedWordIsAllowedAndDoesNotComeBackFromTheSetting()
    {
        Assert.Equal(["official", "официальн"], await ListAsync());
        await using var probe = await StopWordProbe.StartAsync(api.Services);

        var latin = await SendAsync(HttpMethod.Delete, $"{_path}/official", _admin);
        var cyrillic = await SendAsync(HttpMethod.Delete, $"{_path}/{Uri.EscapeDataString("официальн")}", _admin);
        var again = await SendAsync(HttpMethod.Delete, $"{_path}/official", _admin);

        Assert.Equal(HttpStatusCode.NoContent, latin.Status);
        Assert.Equal(HttpStatusCode.NoContent, cyrillic.Status);
        Assert.Equal(HttpStatusCode.NotFound, again.Status);
        Assert.Equal(AdminTopicStopWordEndpoints.NotFoundCode, again.Body.GetProperty("code").GetString());
        // A host that starts now reads the same setting and the same mark: the empty list stays empty.
        await FillAsync();
        Assert.Empty(await ListAsync());
        var topic = await SendAsync(
            HttpMethod.Post, "/api/v1/topics", _admin, new { name = "Официальный клуб", nickname = "official_club" });
        Assert.Equal(HttpStatusCode.Created, topic.Status);
        // The addresses of the site's pages are refused without any list.
        var reserved = await SendAsync(HttpMethod.Post, "/api/v1/topics", _admin, new { name = "Клуб", nickname = "settings" });
        Assert.Equal(["nickname"], ErrorFieldsOf(reserved.Body));
        var edited = await probe.WaitForAsync("official");
        Assert.Equal((_admin, "удалено"), (edited.ActorAccountId, edited.Note));
    }

    [Fact]
    public async Task InstancesThatStartTogetherTakeTheSettingOnce()
    {
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => FillAsync()));

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        Assert.Equal(1, await db.TopicStopListFills.CountAsync(Ct));
        Assert.Equal(2, await db.TopicStopWords.CountAsync(w => w.AddedBy == null, Ct));
    }

    [Fact]
    public async Task ARepeatedOrWrongWordAndAFullListAreRefused()
    {
        var repeated = await SendAsync(HttpMethod.Post, _path, _admin, new { word = "Official" });
        var wrong = await SendAsync(HttpMethod.Post, _path, _admin, new { word = "два слова" });
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            var have = await db.TopicStopWords.CountAsync(Ct);
            db.TopicStopWords.AddRange(Enumerable.Range(0, AdminTopicStopWordEndpoints.MaxWords - have)
                .Select(i => TopicStopWord.Add($"слово{i}", _admin, api.Time.GetUtcNow())));
            await db.SaveChangesAsync(Ct);
        }

        var over = await SendAsync(HttpMethod.Post, _path, _admin, new { word = "лишнее" });

        Assert.Equal(HttpStatusCode.Conflict, repeated.Status);
        Assert.Equal(AdminTopicStopWordEndpoints.ExistsCode, repeated.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
        Assert.Equal(["word"], ErrorFieldsOf(wrong.Body));
        Assert.Equal(HttpStatusCode.Conflict, over.Status);
        Assert.Equal(AdminTopicStopWordEndpoints.LimitReachedCode, over.Body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task OnlyAnAdminSeesAndEditsTheList()
    {
        foreach (var account in new Guid?[] { _moderator, null })
        {
            var expected = account is null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
            Assert.Equal(expected, (await SendAsync(HttpMethod.Get, _path, account)).Status);
            Assert.Equal(expected, (await SendAsync(HttpMethod.Post, _path, account, new { word = "слово" })).Status);
            Assert.Equal(expected, (await SendAsync(HttpMethod.Delete, $"{_path}/official", account)).Status);
        }

        Assert.Equal(["official", "официальн"], await ListAsync());
    }

    private async Task FillAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TopicStopList>().FillOnceAsync(Ct);
    }

    private async Task<string?[]> ListAsync()
    {
        var list = await SendAsync(HttpMethod.Get, _path, _admin);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        return [.. list.Body.EnumerateArray().Select(w => w.GetProperty("word").GetString())];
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

    /// <summary>Listens to <see cref="TopicStopWordEdited"/> on the bus of the API host, as <see cref="BlogChangedProbe"/>.</summary>
    private sealed class StopWordProbe : IAsyncDisposable
    {
        private readonly ConcurrentQueue<TopicStopWordEdited> _events = new();
        private readonly HostReceiveEndpointHandle _endpoint;

        private StopWordProbe(IServiceProvider services) =>
            _endpoint = services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
                $"blogs-tests-stop-word-{Guid.NewGuid():N}",
                (_, e) => e.Handler<TopicStopWordEdited>(c =>
                {
                    _events.Enqueue(c.Message);
                    return Task.CompletedTask;
                }));

        public static async Task<StopWordProbe> StartAsync(IServiceProvider services)
        {
            var probe = new StopWordProbe(services);
            await probe._endpoint.Ready;
            return probe;
        }

        public async Task<TopicStopWordEdited> WaitForAsync(string word)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                if (_events.FirstOrDefault(e => e.Word == word) is { } found)
                {
                    return found;
                }

                Assert.True(DateTime.UtcNow < deadline, $"the edit of «{word}» was not published in 30s");
                await Task.Delay(100, Ct);
            }
        }

        public async ValueTask DisposeAsync() => await _endpoint.StopAsync(CancellationToken.None);
    }
}
