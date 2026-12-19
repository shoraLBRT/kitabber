using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Testing.Api;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-05 (FR-NOTIFY, ADR-0212): the matrix «событие × канал» through <c>/api/v1/notifications/me/settings</c> — the
/// defaults, one checkbox at a time, the channels that deliver, refused choices, no access for a guest; a notification
/// turned off on the site is neither in the feed nor in the counter, while its push still reads it.
/// </summary>
public sealed class NotificationSettingsApiTests(PushApi api) : IClassFixture<PushApi>, IAsyncLifetime
{
    private const string _settings = "/api/v1/notifications/me/settings";
    private readonly Guid _anna = Guid.CreateVersion7();
    private readonly Guid _boris = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await api.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task AnAccountStartsWithTheDefaults()
    {
        using var client = api.CreateClient();
        using var response = await SendAsync(client, HttpMethod.Get, _settings, _anna);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
        var view = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(["site", "push", "mail"], view.GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(
            ["comment_replies", "post_comments", "post_replies", "mentions", "co_authors", "subscription_posts", "reactions",
                "reposts", "subscribers", "topics", "moderation", "digest", "telegram", "achievements"],
            view.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("event").GetString()));
        Assert.Equal((true, false, false), Row(view, "reactions"));
        Assert.Equal((true, true, true), Row(view, "mentions"));
        Assert.Equal((true, true, true), Row(view, "co_authors"));
        Assert.Equal((true, true, false), Row(view, "telegram"));
        Assert.Equal((true, false, false), Row(view, "achievements"));
        // The digest is asked for, and only by mail (E12-07, ADR-0213).
        Assert.Equal((false, false, false), Row(view, "digest"));
        Assert.Equal(
            ["mail"],
            view.GetProperty("events").EnumerateArray().Single(e => e.GetProperty("event").GetString() == "digest")
                .GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(
            ["co_authors", "topics", "moderation", "telegram"],
            view.GetProperty("events").EnumerateArray()
                .Where(e => e.GetProperty("required").EnumerateArray().Any(c => c.GetString() == "site"))
                .Select(e => e.GetProperty("event").GetString()));
    }

    [Fact]
    public async Task EachChoiceIsKeptForItsAccountAndLeavesTheOthers()
    {
        using var client = api.CreateClient();
        await ChooseAsync(client, _anna, "reactions", "site", false);
        await ChooseAsync(client, _anna, "reactions", "push", true);
        var answer = await ChooseAsync(client, _anna, "mentions", "mail", false);

        Assert.Equal((false, true, false), Row(answer, "reactions"));
        Assert.Equal((true, true, false), Row(answer, "mentions"));
        var read = await ReadAsync(client, _anna);
        Assert.Equal((false, true, false), Row(read, "reactions"));
        Assert.Equal((true, true, false), Row(read, "mentions"));
        Assert.Equal((true, false, false), Row(await ReadAsync(client, _boris), "reactions"));

        Assert.Equal((true, true, false), Row(await ChooseAsync(client, _anna, "reactions", "site", true), "reactions"));
    }

    [Fact]
    public async Task TheSameCheckboxFromTwoDevicesAtOnceIsSaved()
    {
        using var client = api.CreateClient();
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            SendAsync(client, HttpMethod.Put, _settings, _anna, new { @event = "reposts", channel = "site", enabled = false })));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.Equal((false, false, false), Row(await ReadAsync(client, _anna), "reposts"));
        foreach (var answer in answers)
        {
            answer.Dispose();
        }
    }

    [Theory]
    [InlineData("moderation", "site", "enabled")]
    [InlineData("topics", "site", "enabled")]
    [InlineData("gifts", "site", "event")]
    [InlineData("reactions", "sms", "channel")]
    public async Task ARefusedChoiceChangesNothing(string row, string channel, string field)
    {
        using var client = api.CreateClient();
        using var response = await SendAsync(
            client, HttpMethod.Put, _settings, _anna, new { @event = row, channel, enabled = false });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), $"no error for {field}");
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Choices.AnyAsync(Ct));
    }

    [Fact]
    public async Task AGuestHasNoSettings()
    {
        using var client = api.CreateClient();
        using var read = await SendAsync(client, HttpMethod.Get, _settings, null);
        using var write = await SendAsync(
            client, HttpMethod.Put, _settings, null, new { @event = "reactions", channel = "site", enabled = false });

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
    }

    // A push about a type turned off on the site: the row of the same post and its counter do not know of it.
    [Fact]
    public async Task ANotificationOffTheSiteIsReadOnlyByItsPush()
    {
        var post = Guid.CreateVersion7();
        var shown = Like(post, 0, onSite: true);
        var hidden = Like(post, 1, onSite: false);
        var alone = Like(Guid.CreateVersion7(), 2, onSite: false);
        await api.SaveAsync<NotificationsDbContext>(shown, hidden, alone);
        using var client = api.CreateClient();

        using var feed = await SendAsync(client, HttpMethod.Get, "/api/v1/notifications/me", _anna);
        var row = Assert.Single(
            (await feed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray());
        Assert.Equal(shown.Id, row.GetProperty("id").GetGuid());
        Assert.Equal(1, row.GetProperty("actorCount").GetInt32());
        Assert.Equal(1, await UnreadAsync(client, HttpMethod.Get, "unread"));

        using var one = await SendAsync(client, HttpMethod.Get, $"/api/v1/notifications/me/{hidden.Id}", _anna);
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);

        Assert.Equal(1, await UnreadAsync(client, HttpMethod.Post, "read", new { ids = new[] { hidden.Id } }));
        Assert.Equal(0, await UnreadAsync(client, HttpMethod.Post, "read", new { ids = new[] { shown.Id } }));
    }

    private Notification Like(Guid post, int minute, bool onSite)
    {
        var actor = Guid.CreateVersion7();
        return new Notification
        {
            Id = Guid.CreateVersion7(),
            RecipientAccountId = _anna,
            Type = NotificationType.Reaction,
            ActorAccountId = actor,
            PostId = post,
            ReactionKind = "like",
            OnSite = onSite,
            SourceKey = $"reaction:post:{post:N}:{actor:N}",
            CreatedAt = api.Time.GetUtcNow().AddMinutes(minute),
        };
    }

    private static (bool Site, bool Push, bool Mail) Row(JsonElement view, string name)
    {
        var row = view.GetProperty("events").EnumerateArray().Single(e => e.GetProperty("event").GetString() == name);
        return (row.GetProperty("site").GetBoolean(), row.GetProperty("push").GetBoolean(), row.GetProperty("mail").GetBoolean());
    }

    private async Task<int> UnreadAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var response = await SendAsync(client, method, $"/api/v1/notifications/me/{path}", _anna, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("unread").GetInt32();
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, Guid account)
    {
        using var response = await SendAsync(client, HttpMethod.Get, _settings, account);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<JsonElement> ChooseAsync(
        HttpClient client, Guid account, string row, string channel, bool enabled)
    {
        using var response = await SendAsync(
            client, HttpMethod.Put, _settings, account, new { @event = row, channel, enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, Guid? account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request, Ct);
    }
}

/// <summary>E12-05 (ADR-0212): with push and the mails off at the site, their columns are not offered, nor the digest (E12-07).</summary>
public sealed class NotificationSettingsWithoutPushApiTests(NotificationsApi api)
    : IClassFixture<NotificationsApi>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await api.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task OnlyTheSiteDelivers()
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications/me/settings");
        request.As(Guid.CreateVersion7().ToString("D"));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        var view = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(["site"], view.GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
        Assert.DoesNotContain(
            "digest", view.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("event").GetString()));
    }
}
