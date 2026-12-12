using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Achievements.IntegrationTests;

/// <summary>The API host with the real Blogs and Achievements modules and the test sign-in.</summary>
public sealed class AchievementsApi : IntegrationApiFactory
{
    public AchievementsApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services => services.AddTestAuthentication());

    /// <summary>The rules are reference data the migration writes (ADR-0260).</summary>
    protected override IEnumerable<string> KeepTables => ["achievements.achievements"];
}

/// <summary>
/// E16-14 (FR-PROFILE, ADR-0260): the showcase of a personal blog lists what its owner earned in the rules' order; it is
/// open to guests except for a hidden profile; a topic, an unknown blog and a malformed address have none.
/// </summary>
public sealed class AchievementApiTests(AchievementsApi api) : IClassFixture<AchievementsApi>, IAsyncLifetime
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
    public async Task AGuestSeesTheEarnedAchievementsInTheRulesOrder()
    {
        var (blog, owner) = await PersonAsync(hidden: false);
        var now = api.Time.GetUtcNow();
        await api.SaveAsync<AchievementsDbContext>(
            Award(owner, "first-comment", now),
            Award(owner, "first-post", now.AddDays(1)),
            Award(Guid.CreateVersion7(), "posts-10", now));

        using var response = await GetAsync(blog, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items");
        Assert.Equal(["first-post", "first-comment"], items.EnumerateArray().Select(i => i.GetProperty("key").GetString()));
        Assert.Equal("Первая статья", items[0].GetProperty("title").GetString());
        Assert.Equal("Опубликовал первый пост.", items[0].GetProperty("description").GetString());
        Assert.Equal(now.AddDays(1), items[0].GetProperty("awardedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task NoAchievementsYetIsAnEmptyShowcase()
    {
        var (blog, _) = await PersonAsync(hidden: false);

        using var response = await GetAsync(blog, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task AHiddenProfilesShowcaseIsClosedToGuestsOnly()
    {
        var (blog, owner) = await PersonAsync(hidden: true);
        await api.SaveAsync<AchievementsDbContext>(Award(owner, "first-post", api.Time.GetUtcNow()));

        using var guest = await GetAsync(blog, null);
        Assert.Equal(HttpStatusCode.Forbidden, guest.StatusCode);
        Assert.Equal(
            AchievementEndpoints.ProfileHiddenCode,
            (await guest.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());

        using var reader = await GetAsync(blog, await SaveAccountAsync());
        Assert.Equal(HttpStatusCode.OK, reader.StatusCode);
        Assert.Equal(1, (await reader.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ATopicAnUnknownBlogAndAMalformedAddressHaveNoShowcase()
    {
        var topic = Subsite.CreateTopic("Книги", "books_achievements", Guid.CreateVersion7(), api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(topic);

        using var ofTopic = await GetAsync(topic.Id, null);
        Assert.Equal(HttpStatusCode.NotFound, ofTopic.StatusCode);
        Assert.Equal(
            AchievementEndpoints.BlogNotFoundCode,
            (await ofTopic.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());

        using var unknown = await GetAsync(Guid.CreateVersion7(), null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        using var malformed = await _client.GetAsync(new Uri("/api/v1/achievements/blogs/not-a-guid", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
    }

    private static AccountAchievement Award(Guid account, string key, DateTimeOffset at) =>
        new() { AccountId = account, AchievementKey = key, AwardedAt = at };

    private async Task<(Guid Blog, Guid Owner)> PersonAsync(bool hidden)
    {
        var owner = Guid.CreateVersion7();
        var blog = Subsite.CreatePersonal(owner, api.Time.GetUtcNow());
        if (hidden)
        {
            blog.SetPrivacy(hiddenProfile: true, showPostsToEveryone: true);
        }

        await api.SaveAsync<BlogsDbContext>(blog);
        return (blog.Id, owner);
    }

    private async Task<Guid> SaveAccountAsync()
    {
        var account = new Account { Id = Guid.CreateVersion7(), CreatedAt = api.Time.GetUtcNow() };
        account.ConfirmEmail("reader@example.test", "reader@example.test", api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task<HttpResponseMessage> GetAsync(Guid blog, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/achievements/blogs/{blog:D}");
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
