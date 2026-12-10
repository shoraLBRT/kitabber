using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Blogs.Contracts;
using Platform.Telegram.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E19-03 (FR-TG-1, ADR-0238): the author links a Telegram channel to the blog by publishing a one-time code in it and
/// confirming the channel the code was seen in. Without the code in a channel's post nothing is linked, a channel goes to
/// one blog, and an unlinked channel is no longer carried over.
/// </summary>
public sealed class ChannelLinkApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private const string _path = "/api/v1/profiles/me/channels";
    private static readonly string[] _textAndPhoto = ["text", "photo"];
    private static readonly string[] _textOnly = ["text"];
    private static readonly string[] _unknownKind = ["music"];
    private static long _update;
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
    public async Task TheCodeInTheChannelAndTheAuthorsConfirmationLinkIt()
    {
        var author = Guid.CreateVersion7();
        using var empty = await SendAsync(HttpMethod.Get, author);
        var code = await CodeAsync(author);

        Assert.True(await SeeAsync(Channel(-1001, "Мой канал", "mine"), $"Привязываю блог: {code.ToLowerInvariant()}"));
        var waiting = await ReadAsync(await SendAsync(HttpMethod.Get, author));
        using var confirmed = await SendAsync(HttpMethod.Post, author, "/confirm");
        var linked = await ReadAsync(await SendAsync(HttpMethod.Get, author));

        Assert.Equal(0, (await ReadAsync(empty)).GetProperty("channels").GetArrayLength());
        var seen = waiting.GetProperty("request").GetProperty("seen");
        Assert.Equal("-1001", seen.GetProperty("channel").GetString());
        Assert.Equal("Мой канал", seen.GetProperty("title").GetString());
        Assert.Equal("https://t.me/mine", seen.GetProperty("url").GetString());
        Assert.Equal(0, waiting.GetProperty("channels").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal("-1001", (await ReadAsync(confirmed)).GetProperty("channel").GetString());
        var channel = Assert.Single(linked.GetProperty("channels").EnumerateArray());
        Assert.Equal("-1001", channel.GetProperty("channel").GetString());
        Assert.Equal("https://t.me/mine", channel.GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, linked.GetProperty("request").ValueKind);
        Assert.Equal(await BlogOfAccountAsync(author), await BlogOfChannelAsync("-1001"));
    }

    [Fact]
    public async Task NothingIsLinkedWithoutTheCodeInAChannelsPost()
    {
        var author = Guid.CreateVersion7();
        var code = await CodeAsync(author);

        using var early = await SendAsync(HttpMethod.Post, author, "/confirm");
        var group = await SeeAsync(new TelegramChat(-1002, TelegramChatKind.Group, "Группа", null), code);
        var forwarded = await SeeAsync(Channel(-1003, "Пересылка", null), code, new TelegramForward(-1999, 5, false));
        var unknown = await SeeAsync(Channel(-1004, "Чужой код", null), ChannelLinkRules.NewCode());
        using var still = await SendAsync(HttpMethod.Post, author, "/confirm");
        using var guest = await SendAsync(HttpMethod.Post, null, "/request");

        await AssertProblemAsync(early, HttpStatusCode.Conflict, ChannelEndpoints.NotSeen);
        Assert.False(group);
        Assert.False(forwarded);
        Assert.False(unknown);
        await AssertProblemAsync(still, HttpStatusCode.Conflict, ChannelEndpoints.NotSeen);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        foreach (var chat in new[] { "-1002", "-1003", "-1004" })
        {
            Assert.Null(await BlogOfChannelAsync(chat));
        }
    }

    [Fact]
    public async Task AnOldCodeOrAReplacedOneIsNotTaken()
    {
        var author = Guid.CreateVersion7();
        var first = await CodeAsync(author);
        var second = await CodeAsync(author);

        var replaced = await SeeAsync(Channel(-1005, "Старый код", null), first);
        api.Time.Advance(ChannelLinkRules.CodeLifetime);
        var expired = await SeeAsync(Channel(-1006, "Поздно", null), second);
        var listed = await ReadAsync(await SendAsync(HttpMethod.Get, author));
        using var confirm = await SendAsync(HttpMethod.Post, author, "/confirm");

        Assert.NotEqual(first, second);
        Assert.False(replaced);
        Assert.False(expired);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("request").ValueKind);
        await AssertProblemAsync(confirm, HttpStatusCode.Conflict, ChannelEndpoints.NotSeen);
    }

    [Fact]
    public async Task ACodeSeenButConfirmedTooLateIsRefused()
    {
        var author = Guid.CreateVersion7();
        var code = await CodeAsync(author);
        Assert.True(await SeeAsync(Channel(-1007, "Канал", null), code));

        api.Time.Advance(ChannelLinkRules.CodeLifetime);
        using var confirm = await SendAsync(HttpMethod.Post, author, "/confirm");

        await AssertProblemAsync(confirm, HttpStatusCode.Conflict, ChannelEndpoints.Expired);
        Assert.Null(await BlogOfChannelAsync("-1007"));
    }

    [Fact]
    public async Task AChannelGoesToOneBlog()
    {
        var owner = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await LinkAsync(owner, -1008);

        // The code of the second author copied into the first one's channel, where the bot is an administrator.
        Assert.True(await SeeAsync(Channel(-1008, "Занятый", null), await CodeAsync(other)));
        using var taken = await SendAsync(HttpMethod.Post, other, "/confirm");
        // The owner confirms the same channel once more: it stays linked.
        Assert.True(await SeeAsync(Channel(-1008, "Занятый", null), await CodeAsync(owner)));
        using var again = await SendAsync(HttpMethod.Post, owner, "/confirm");

        await AssertProblemAsync(taken, HttpStatusCode.Conflict, ChannelEndpoints.Taken);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(await BlogOfAccountAsync(owner), await BlogOfChannelAsync("-1008"));
        Assert.Equal(0, (await ReadAsync(await SendAsync(HttpMethod.Get, other))).GetProperty("channels").GetArrayLength());
    }

    [Fact]
    public async Task AChannelCopiedAfterTheFirstOneDoesNotReplaceIt()
    {
        var author = Guid.CreateVersion7();
        var code = await CodeAsync(author);

        Assert.True(await SeeAsync(Channel(-1009, "Первый", null), code));
        Assert.False(await SeeAsync(Channel(-1010, "Копия", null), code));
        using var confirmed = await SendAsync(HttpMethod.Post, author, "/confirm");

        Assert.Equal("-1009", (await ReadAsync(confirmed)).GetProperty("channel").GetString());
        Assert.Null(await BlogOfChannelAsync("-1010"));
    }

    [Fact]
    public async Task TheAuthorUnlinksTheChannelAndItIsNoLongerCarriedOver()
    {
        var author = Guid.CreateVersion7();
        var stranger = Guid.CreateVersion7();
        await LinkAsync(author, -1011);
        await LinkAsync(author, -1012);

        using var foreign = await SendAsync(HttpMethod.Delete, stranger, "/-1011");
        using var guest = await SendAsync(HttpMethod.Delete, null, "/-1011");
        using var unlinked = await SendAsync(HttpMethod.Delete, author, "/-1011");
        using var twice = await SendAsync(HttpMethod.Delete, author, "/-1011");
        var left = await ReadAsync(await SendAsync(HttpMethod.Get, author));

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, unlinked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, twice.StatusCode);
        Assert.Null(await BlogOfChannelAsync("-1011"));
        Assert.Equal(await BlogOfAccountAsync(author), await BlogOfChannelAsync("-1012"));
        Assert.Equal("-1012", Assert.Single(left.GetProperty("channels").EnumerateArray()).GetProperty("channel").GetString());
    }

    [Fact]
    public async Task UnlinkingAnnouncesTheAuthorsChoiceForTheCarriedOverPosts()
    {
        // E19-18 (FR-TG-1, ADR-0256): the author keeps the posts or hides them; the event carries the choice.
        var events = new System.Collections.Concurrent.ConcurrentQueue<ChannelUnlinked>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"blogs-tests-channel-unlinked-{Guid.NewGuid():N}",
            (_, e) => e.Handler<ChannelUnlinked>(c =>
            {
                events.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            var author = Guid.CreateVersion7();
            await LinkAsync(author, -1015);
            await LinkAsync(author, -1016);

            using var unknown = await SendAsync(HttpMethod.Delete, author, "/-1015?posts=delete");
            using var hidden = await SendAsync(HttpMethod.Delete, author, "/-1015?posts=hide");
            using var kept = await SendAsync(HttpMethod.Delete, author, "/-1016");

            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, hidden.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, kept.StatusCode);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (events.Count(e => e.OwnerAccountId == author) < 2)
            {
                Assert.True(DateTime.UtcNow < deadline, "the unlinking was not published in 30s");
                await Task.Delay(100, Ct);
            }

            var blog = await BlogOfAccountAsync(author);
            Assert.Equal(
                [("-1015", true), ("-1016", false)],
                events.Where(e => e.OwnerAccountId == author && e.BlogId == blog)
                    .Select(e => (e.Channel, e.HidePosts)).OrderBy(e => e.Channel));
        }
        finally
        {
            await endpoint.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task TheAuthorChoosesWhatBecomesOfTheChannelsNewPosts()
    {
        var author = Guid.CreateVersion7();
        var stranger = Guid.CreateVersion7();
        await LinkAsync(author, -1014);
        var fresh = Assert.Single((await ReadAsync(await SendAsync(HttpMethod.Get, author))).GetProperty("channels").EnumerateArray());

        using var auto = await RelayAsync(author, "/-1014", "auto");
        using var foreign = await RelayAsync(stranger, "/-1014", "off");
        using var guest = await RelayAsync(null, "/-1014", "off");
        using var unknown = await RelayAsync(author, "/-1014", "sometimes");
        using var missing = await RelayAsync(author, "/-1099", "off");

        // A freshly linked channel asks the author (FR-TG-4).
        Assert.Equal("confirm", fresh.GetProperty("relay").GetString());
        Assert.Equal(HttpStatusCode.OK, auto.StatusCode);
        Assert.Equal("auto", (await ReadAsync(auto)).GetProperty("relay").GetString());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.True((await ReadAsync(unknown)).GetProperty("errors").TryGetProperty("relay", out _));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        var relay = await scope.ServiceProvider.GetRequiredService<IBlogChannels>().RelayOfAsync("-1014", Ct);
        Assert.Equal(
            new ChannelRelay(await BlogOfAccountAsync(author), author, ChannelRelayMode.Auto, ChannelFilter.None), relay);
    }

    [Fact]
    public async Task TheAuthorChoosesWhichNewPostsAreCarried()
    {
        var author = Guid.CreateVersion7();
        var stranger = Guid.CreateVersion7();
        await LinkAsync(author, -1017);
        var fresh = Assert.Single((await ReadAsync(await SendAsync(HttpMethod.Get, author))).GetProperty("channels").EnumerateArray());

        using var narrowed = await SettingAsync(
            author, "/-1017/filter", new { hashtag = " #Сад_2026 ", kinds = _textAndPhoto, minLength = 100 });
        using var foreign = await SettingAsync(stranger, "/-1017/filter", new { kinds = _textOnly, minLength = 0 });
        using var guest = await SettingAsync(null, "/-1017/filter", new { kinds = _textOnly, minLength = 0 });
        using var wrong = await SettingAsync(
            author, "/-1017/filter", new { hashtag = "два слова", kinds = _unknownKind, minLength = 5000 });
        using var nothing = await SettingAsync(author, "/-1017/filter", new { kinds = Array.Empty<string>() });
        using var missing = await SettingAsync(author, "/-1099/filter", new { kinds = _textOnly, minLength = 0 });

        // A freshly linked channel carries every post (FR-TG-7, ADR-0249).
        var before = fresh.GetProperty("filter");
        Assert.Equal(JsonValueKind.Null, before.GetProperty("hashtag").ValueKind);
        Assert.Equal(["text", "photo", "video", "poll", "file"], before.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
        Assert.Equal(0, before.GetProperty("minLength").GetInt32());
        Assert.Equal(HttpStatusCode.OK, narrowed.StatusCode);
        var after = (await ReadAsync(narrowed)).GetProperty("filter");
        Assert.Equal("сад_2026", after.GetProperty("hashtag").GetString());
        Assert.Equal(["text", "photo"], after.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
        Assert.Equal(100, after.GetProperty("minLength").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var errors = (await ReadAsync(wrong)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("hashtag", out _) && errors.TryGetProperty("kinds", out _) && errors.TryGetProperty("minLength", out _));
        Assert.Equal(HttpStatusCode.BadRequest, nothing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var relay = await RelayOfAsync("-1017");
        Assert.Equal(new ChannelFilter("сад_2026", ChannelContentKinds.Text | ChannelContentKinds.Photo, 100), relay!.Filter);
    }

    [Fact]
    public async Task TheAuthorSendsTheNewPostsToATopic()
    {
        var author = Guid.CreateVersion7();
        await LinkAsync(author, -1018);
        var blog = await BlogOfAccountAsync(author);
        Guid topic, hidden;
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            var open = Subsite.CreateTopic("Сад", "garden_" + author.ToString("N")[..8], Guid.CreateVersion7(), api.Time.GetUtcNow());
            var closed = Subsite.CreateTopic("Огород", "veg_" + author.ToString("N")[..8], Guid.CreateVersion7(), api.Time.GetUtcNow());
            closed.SetHiddenByAdmin(true);
            db.Subsites.AddRange(open, closed);
            await db.SaveChangesAsync(Ct);
            (topic, hidden) = (open.Id, closed.Id);
        }

        var fresh = Assert.Single((await ReadAsync(await SendAsync(HttpMethod.Get, author))).GetProperty("channels").EnumerateArray());
        using var chosen = await SettingAsync(author, "/-1018/topic", new { topicId = topic });
        var relayToTopic = await RelayOfAsync("-1018");
        using var refused = await SettingAsync(author, "/-1018/topic", new { topicId = hidden });
        using var personal = await SettingAsync(author, "/-1018/topic", new { topicId = blog });
        using var unknown = await SettingAsync(author, "/-1018/topic", new { topicId = Guid.CreateVersion7() });
        using var stranger = await SettingAsync(Guid.CreateVersion7(), "/-1018/topic", new { topicId = topic });
        using var guest = await SettingAsync(null, "/-1018/topic", new { topicId = topic });

        // The blog itself until the author chooses a topic (ADR-0249).
        Assert.Equal(JsonValueKind.Null, fresh.GetProperty("topicId").ValueKind);
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        Assert.Equal(topic, (await ReadAsync(chosen)).GetProperty("topicId").GetGuid());
        Assert.Equal((topic, author), (relayToTopic!.BlogId, relayToTopic.OwnerAccountId));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, personal.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.True((await ReadAsync(unknown)).GetProperty("errors").TryGetProperty("topicId", out _));
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);

        // A topic hidden after the choice takes no posts: they go to the blog.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            (await db.Subsites.SingleAsync(s => s.Id == topic, Ct)).SetHiddenByAdmin(true);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(blog, (await RelayOfAsync("-1018"))!.BlogId);
        using var back = await SettingAsync(author, "/-1018/topic", new { topicId = (Guid?)null });
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(back)).GetProperty("topicId").ValueKind);
    }

    [Fact]
    public async Task TheAuthorHidesTheLinkToTheOriginal()
    {
        var author = Guid.CreateVersion7();
        var stranger = Guid.CreateVersion7();
        await LinkAsync(author, -1015);
        var fresh = Assert.Single((await ReadAsync(await SendAsync(HttpMethod.Get, author))).GetProperty("channels").EnumerateArray());

        using var hidden = await OriginalLinkAsync(author, "/-1015", new { shown = false });
        using var foreign = await OriginalLinkAsync(stranger, "/-1015", new { shown = true });
        using var guest = await OriginalLinkAsync(null, "/-1015", new { shown = true });
        using var empty = await OriginalLinkAsync(author, "/-1015", new { });
        using var missing = await OriginalLinkAsync(author, "/-1099", new { shown = true });

        // A freshly linked channel shows the link (FR-TG-5).
        Assert.True(fresh.GetProperty("originalLink").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);
        Assert.False((await ReadAsync(hidden)).GetProperty("originalLink").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.True((await ReadAsync(empty)).GetProperty("errors").TryGetProperty("shown", out _));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IBlogDirectory>();
        Assert.Equal(["-1015"], await directory.ChannelsHidingOriginalLinkAsync(["-1015", "-1099"], Ct));
        using var shownAgain = await OriginalLinkAsync(author, "/-1015", new { shown = true });
        Assert.Empty(await directory.ChannelsHidingOriginalLinkAsync(["-1015"], Ct));
    }

    [Fact]
    public async Task TheAuthorTurnsTheGuestCommentsOn()
    {
        var author = Guid.CreateVersion7();
        var stranger = Guid.CreateVersion7();
        await LinkAsync(author, -1016);
        var fresh = Assert.Single((await ReadAsync(await SendAsync(HttpMethod.Get, author))).GetProperty("channels").EnumerateArray());
        await using var scope = api.Services.CreateAsyncScope();
        var channels = scope.ServiceProvider.GetRequiredService<IBlogChannels>();
        var before = await channels.TakesGuestCommentsAsync("-1016", Ct);

        using var on = await SettingAsync(author, "/-1016/guest-comments", new { taken = true });
        using var foreign = await SettingAsync(stranger, "/-1016/guest-comments", new { taken = false });
        using var guest = await SettingAsync(null, "/-1016/guest-comments", new { taken = false });
        using var empty = await SettingAsync(author, "/-1016/guest-comments", new { });
        using var missing = await SettingAsync(author, "/-1099/guest-comments", new { taken = true });

        // Off until the author turns them on (ADR-0003, question 5; ADR-0245).
        Assert.False(fresh.GetProperty("guestComments").GetBoolean());
        Assert.False(before);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True((await ReadAsync(on)).GetProperty("guestComments").GetBoolean());
        Assert.True(await channels.TakesGuestCommentsAsync("-1016", Ct));
        Assert.False(await channels.TakesGuestCommentsAsync("-1099", Ct));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.True((await ReadAsync(empty)).GetProperty("errors").TryGetProperty("taken", out _));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var off = await SettingAsync(author, "/-1016/guest-comments", new { taken = false });
        Assert.False(await channels.TakesGuestCommentsAsync("-1016", Ct));
    }

    [Fact]
    public async Task TheAuthorTurnsTheAnnouncementsOn()
    {
        var author = Guid.CreateVersion7();
        var stranger = Guid.CreateVersion7();
        await LinkAsync(author, -1017);
        var fresh = Assert.Single((await ReadAsync(await SendAsync(HttpMethod.Get, author))).GetProperty("channels").EnumerateArray());
        await using var scope = api.Services.CreateAsyncScope();
        var channels = scope.ServiceProvider.GetRequiredService<IBlogChannels>();
        var before = await channels.AnnouncingChannelsAsync(author, Ct);

        using var on = await SettingAsync(author, "/-1017/announcements", new { announced = true });
        using var foreign = await SettingAsync(stranger, "/-1017/announcements", new { announced = false });
        using var guest = await SettingAsync(null, "/-1017/announcements", new { announced = false });
        using var empty = await SettingAsync(author, "/-1017/announcements", new { });

        // Off until the author turns them on: the bot posts in their channel (FR-TG-8, ADR-0257).
        Assert.False(fresh.GetProperty("announcements").GetBoolean());
        Assert.Empty(before);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True((await ReadAsync(on)).GetProperty("announcements").GetBoolean());
        Assert.Equal(["-1017"], (await channels.AnnouncingChannelsAsync(author, Ct)).Select(c => c.Channel));
        Assert.Empty(await channels.AnnouncingChannelsAsync(stranger, Ct));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.True((await ReadAsync(empty)).GetProperty("errors").TryGetProperty("announced", out _));
        using var off = await SettingAsync(author, "/-1017/announcements", new { announced = false });
        Assert.Empty(await channels.AnnouncingChannelsAsync(author, Ct));
    }

    [Fact]
    public async Task TheAuthorDropsTheRequest()
    {
        var author = Guid.CreateVersion7();
        var code = await CodeAsync(author);

        using var dropped = await SendAsync(HttpMethod.Delete, author, "/request");
        var seen = await SeeAsync(Channel(-1013, "Канал", null), code);

        Assert.Equal(HttpStatusCode.NoContent, dropped.StatusCode);
        Assert.False(seen);
    }

    private static TelegramChat Channel(long id, string title, string? username) =>
        new(id, TelegramChatKind.Channel, title, username);

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await ReadAsync(response)).GetProperty("code").GetString());
    }

    private async Task LinkAsync(Guid author, long channel)
    {
        Assert.True(await SeeAsync(Channel(channel, "Канал", null), await CodeAsync(author)));
        using var confirmed = await SendAsync(HttpMethod.Post, author, "/confirm");
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
    }

    private async Task<string> CodeAsync(Guid author)
    {
        using var response = await SendAsync(HttpMethod.Post, author, "/request");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var request = await ReadAsync(response);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("seen").ValueKind);
        return request.GetProperty("code").GetString()!;
    }

    // What the consumer of the channels' posts does with an event of the gateway.
    private async Task<bool> SeeAsync(TelegramChat chat, string text, TelegramForward? forward = null)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChannelLinks>().SeeAsync(
            new TelegramMessageReceived
            {
                UpdateId = Interlocked.Increment(ref _update),
                ReceivedAt = api.Time.GetUtcNow(),
                Chat = chat,
                MessageId = 1,
                SentAt = api.Time.GetUtcNow(),
                Forward = forward,
                Text = text,
            },
            Ct);
    }

    private async Task<Guid?> BlogOfChannelAsync(string channel)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IBlogChannels>().BlogOfAsync(channel, Ct);
    }

    private async Task<ChannelRelay?> RelayOfAsync(string channel)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IBlogChannels>().RelayOfAsync(channel, Ct);
    }

    private async Task<Guid> BlogOfAccountAsync(Guid account)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<PersonalBlogs>().FindAsync(account, Ct))!.Id;
    }

    private async Task<HttpResponseMessage> RelayAsync(Guid? account, string channel, string relay)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, _path + channel + "/relay")
        {
            Content = JsonContent.Create(new { relay }),
        };
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> OriginalLinkAsync(Guid? account, string channel, object body) =>
        SettingAsync(account, channel + "/original-link", body);

    private async Task<HttpResponseMessage> SettingAsync(Guid? account, string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, _path + path)
        {
            Content = JsonContent.Create(body),
        };
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Guid? account, string suffix = "")
    {
        using var request = new HttpRequestMessage(method, _path + suffix);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
