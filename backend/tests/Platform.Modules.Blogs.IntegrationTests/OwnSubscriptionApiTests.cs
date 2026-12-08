using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E11-05 (FR-SUB, ADR-0130): the section «Подписки» — one's own subscriptions, the newest first, searched by name and
/// nickname and narrowed to blogs or topics — and the unsubscribe from several of them in one action, only one's own
/// and idempotent.
/// </summary>
public sealed class OwnSubscriptionApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheSectionListsOnlyOnesOwnSubscriptionsNewestFirst()
    {
        var reader = NewAccount();
        var other = NewAccount();
        var author = await PersonalAsync("Автор", "author");
        var science = await TopicAsync("Наука", "science");
        var games = await TopicAsync("Игры", "games");
        await FollowAsync(reader, author);
        await FollowAsync(reader, science);
        await FollowAsync(other, games);

        var page = await GetAsync("/api/v1/subscriptions", reader);

        Assert.Equal([science.Id, author.Id], Ids(page));
        Assert.All(Items(page), c =>
        {
            Assert.True(c.GetProperty("subscribed").GetBoolean());
            Assert.False(c.GetProperty("own").GetBoolean());
        });
        Assert.Empty(Items(await GetAsync("/api/v1/subscriptions", NewAccount())));
    }

    [Fact]
    public async Task TheSearchFindsANameOrANicknameAndTheTypeNarrowsTheList()
    {
        var reader = NewAccount();
        var author = await PersonalAsync("Мария Книжная", "masha");
        var books = await TopicAsync("Книги", "books");
        var science = await TopicAsync("Наука", "science_100");
        await FollowAsync(reader, author);
        await FollowAsync(reader, books);
        await FollowAsync(reader, science);

        Assert.Equal([author.Id], Ids(await GetAsync("/api/v1/subscriptions?q=%20кНиж%20", reader)));
        Assert.Equal([books.Id, author.Id], Ids(await GetAsync("/api/v1/subscriptions?q=Кни", reader)));
        Assert.Equal([author.Id], Ids(await GetAsync("/api/v1/subscriptions?q=MASH", reader)));
        // «_» matches itself, not any character.
        Assert.Equal([science.Id], Ids(await GetAsync("/api/v1/subscriptions?q=e_1", reader)));
        Assert.Empty(Items(await GetAsync("/api/v1/subscriptions?q=e_x", reader)));
        Assert.Equal([science.Id, books.Id], Ids(await GetAsync("/api/v1/subscriptions?type=topic", reader)));
        Assert.Equal([author.Id], Ids(await GetAsync("/api/v1/subscriptions?type=personal", reader)));
        Assert.Equal([books.Id], Ids(await GetAsync("/api/v1/subscriptions?type=topic&q=книг", reader)));
    }

    [Fact]
    public async Task TheListGoesPageByPage()
    {
        var reader = NewAccount();
        for (var i = 0; i < 5; i++)
        {
            await FollowAsync(reader, await TopicAsync($"Тема {i}", $"topic{i}"));
        }

        var first = await GetAsync("/api/v1/subscriptions?limit=3", reader);
        var cursor = first.GetProperty("nextCursor").GetString();
        var second = await GetAsync($"/api/v1/subscriptions?limit=3&cursor={cursor}", reader);

        Assert.Equal(3, Items(first).Length);
        Assert.Equal(2, Items(second).Length);
        Assert.Equal(5, Ids(first).Concat(Ids(second)).Distinct().Count());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task SeveralSubscriptionsGoInOneActionAndOnlyOnesOwn()
    {
        var reader = NewAccount();
        var other = NewAccount();
        var author = await PersonalAsync("Автор", "author");
        var science = await TopicAsync("Наука", "science");
        var games = await TopicAsync("Игры", "games");
        await FollowAsync(reader, author);
        await FollowAsync(reader, science);
        await FollowAsync(reader, games);
        await FollowAsync(other, science);

        var (status, body) = await UnsubscribeAsync(reader, author.Id, science.Id, Guid.CreateVersion7());

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, body.GetProperty("unsubscribed").GetInt32());
        Assert.Equal([games.Id], Ids(await GetAsync("/api/v1/subscriptions", reader)));
        // Someone else's subscription to the same topic stays.
        Assert.Equal([science.Id], Ids(await GetAsync("/api/v1/subscriptions", other)));
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        Assert.Equal(1, await db.Subscriptions.CountAsync(s => s.SubsiteId == science.Id, Ct));
    }

    [Fact]
    public async Task UnsubscribingAgainChangesNothing()
    {
        var reader = NewAccount();
        var science = await TopicAsync("Наука", "science");
        await FollowAsync(reader, science);

        var first = await UnsubscribeAsync(reader, science.Id, science.Id);
        var again = await UnsubscribeAsync(reader, science.Id);

        Assert.Equal(1, first.Body.GetProperty("unsubscribed").GetInt32());
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(0, again.Body.GetProperty("unsubscribed").GetInt32());
    }

    [Fact]
    public async Task AGuestIsRefusedAndABadRequestIsAValidationProblem()
    {
        var reader = NewAccount();
        using var guestList = await _client.GetAsync("/api/v1/subscriptions", Ct);
        using var guestUnsubscribe = await _client.PostAsJsonAsync(
            "/api/v1/subscriptions/unsubscribe", new { blogIds = new[] { Guid.CreateVersion7() } }, Ct);

        var none = await UnsubscribeAsync(reader);
        var tooMany = await UnsubscribeAsync(
            reader, [.. Enumerable.Range(0, OwnSubscriptionRules.MaxBulk + 1).Select(_ => Guid.CreateVersion7())]);
        var longSearch = await SendAsync(HttpMethod.Get, $"/api/v1/subscriptions?q={new string('а', 51)}", reader);
        var badType = await SendAsync(HttpMethod.Get, "/api/v1/subscriptions?type=post", reader);
        var badLimit = await SendAsync(HttpMethod.Get, "/api/v1/subscriptions?limit=0", reader);

        Assert.Equal(HttpStatusCode.Unauthorized, guestList.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guestUnsubscribe.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, none.Status);
        Assert.True(none.Body.GetProperty("errors").TryGetProperty("blogIds", out _));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.Status);
        Assert.Equal(HttpStatusCode.BadRequest, longSearch.Status);
        Assert.True(longSearch.Body.GetProperty("errors").TryGetProperty("q", out _));
        Assert.Equal(HttpStatusCode.BadRequest, badType.Status);
        Assert.True(badType.Body.GetProperty("errors").TryGetProperty("type", out _));
        Assert.Equal(HttpStatusCode.BadRequest, badLimit.Status);
    }

    [Fact]
    public async Task TheMarksTellWhatTheAccountFollowsAndMayFollow()
    {
        var reader = NewAccount();
        var own = Subsite.CreatePersonal(reader, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(own);
        var ownTopic = Subsite.CreateTopic("Моя тема", "mine", reader, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(ownTopic);
        var author = await PersonalAsync("Автор", "author");
        var science = await TopicAsync("Наука", "science");
        var hidden = Subsite.CreateTopic("Скрытая", "hidden", NewAccount(), api.Time.GetUtcNow());
        hidden.SetHiddenByAdmin(true);
        await api.SaveAsync<BlogsDbContext>(hidden);
        await FollowAsync(reader, science);
        await FollowAsync(NewAccount(), author);

        var body = await GetAsync(
            Marks(own.Id, ownTopic.Id, author.Id, science.Id, science.Id, hidden.Id, Guid.CreateVersion7()), reader);

        var marks = body.GetProperty("blogs").EnumerateArray().ToDictionary(
            b => b.GetProperty("id").GetGuid(),
            b => (Subscribed: b.GetProperty("subscribed").GetBoolean(), Can: b.GetProperty("canSubscribe").GetBoolean()));
        Assert.Equal(5, marks.Count);
        Assert.Equal((false, false), marks[own.Id]);
        Assert.Equal((false, true), marks[ownTopic.Id]);
        Assert.Equal((false, true), marks[author.Id]);
        Assert.Equal((true, true), marks[science.Id]);
        Assert.Equal((false, false), marks[hidden.Id]);
    }

    [Fact]
    public async Task TheMarksNeedAnAccountAndTakeAtMostAHundredBlogs()
    {
        var reader = NewAccount();
        using var guest = await _client.GetAsync(Marks(Guid.CreateVersion7()), Ct);
        var none = await GetAsync("/api/v1/subscriptions/marks", reader);
        var most = await SendAsync(HttpMethod.Get, Marks(Many(OwnSubscriptionRules.MaxMarks)), reader);
        var tooMany = await SendAsync(HttpMethod.Get, Marks(Many(OwnSubscriptionRules.MaxMarks + 1)), reader);
        var malformed = await SendAsync(HttpMethod.Get, "/api/v1/subscriptions/marks?ids=books", reader);

        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Empty(none.GetProperty("blogs").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, most.Status);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.Status);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.Status);
        Assert.True(malformed.Body.GetProperty("errors").TryGetProperty("ids", out _));
    }

    private static Guid[] Many(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];

    private static string Marks(params Guid[] ids) =>
        $"/api/v1/subscriptions/marks?{string.Join('&', ids.Select(id => $"ids={id}"))}";

    private Guid NewAccount() => Guid.CreateVersion7(api.Time.GetUtcNow());

    private async Task<Subsite> PersonalAsync(string name, string nickname)
    {
        var blog = Subsite.CreatePersonal(NewAccount(), api.Time.GetUtcNow());
        blog.Rename(name);
        blog.SetNickname(nickname);
        await api.SaveAsync<BlogsDbContext>(blog);
        return blog;
    }

    private async Task<Subsite> TopicAsync(string name, string nickname)
    {
        var topic = Subsite.CreateTopic(name, nickname, NewAccount(), api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(topic);
        return topic;
    }

    // Each subscription is newer than the one before, so the order is known.
    private async Task FollowAsync(Guid account, Subsite blog)
    {
        await api.SaveAsync<BlogsDbContext>(Subscription.Create(account, blog.Id, api.Time.GetUtcNow()));
        api.Time.Advance(TimeSpan.FromSeconds(1));
    }

    private static JsonElement[] Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    private static Guid[] Ids(JsonElement page) => [.. Items(page).Select(c => c.GetProperty("id").GetGuid())];

    private Task<(HttpStatusCode Status, JsonElement Body)> UnsubscribeAsync(Guid account, params Guid[] blogIds) =>
        SendAsync(HttpMethod.Post, "/api/v1/subscriptions/unsubscribe", account, new { blogIds });

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, Guid account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.As(account.ToString("D"));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private async Task<JsonElement> GetAsync(string path, Guid account)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, path, account);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }
}

/// <summary>The rules of the section «Подписки» apart from the database (ADR-0130).</summary>
public sealed class OwnSubscriptionRulesTests
{
    [Theory]
    [InlineData(null, OwnSubscriptionKind.All)]
    [InlineData("", OwnSubscriptionKind.All)]
    [InlineData("all", OwnSubscriptionKind.All)]
    [InlineData("personal", OwnSubscriptionKind.Personal)]
    [InlineData("topic", OwnSubscriptionKind.Topic)]
    public void TheTypeNamesTheKind(string? type, OwnSubscriptionKind kind) =>
        Assert.Equal(kind, OwnSubscriptionRules.ParseKind(type));

    [Fact]
    public void AnUnknownTypeIsNoKind() => Assert.Null(OwnSubscriptionRules.ParseKind("Topic"));

    [Fact]
    public void ABulkTakesOneToAHundredRealBlogs()
    {
        Assert.NotNull(OwnSubscriptionRules.BulkProblem(null));
        Assert.NotNull(OwnSubscriptionRules.BulkProblem([]));
        Assert.NotNull(OwnSubscriptionRules.BulkProblem([Guid.Empty]));
        Assert.NotNull(OwnSubscriptionRules.BulkProblem(
            [.. Enumerable.Range(0, OwnSubscriptionRules.MaxBulk + 1).Select(_ => Guid.NewGuid())]));
        Assert.Null(OwnSubscriptionRules.BulkProblem([Guid.NewGuid()]));
        Assert.Null(OwnSubscriptionRules.BulkProblem(
            [.. Enumerable.Range(0, OwnSubscriptionRules.MaxBulk).Select(_ => Guid.NewGuid())]));
    }
}
