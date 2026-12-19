using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>The API host with the check of repeated texts on, as on a stand (the test default turns it off).</summary>
public sealed class AntispamApi : IntegrationApiFactory
{
    public AntispamApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        WithModule(services => services.AddTestAuthentication());
        WithSetting(AntispamSettings.DuplicateMinLengthKey, "30");
    }
}

/// <summary>
/// E15-08 (ADR-0172): the lists of the antispam edited by an admin, their actions at publishing and editing posts and
/// writing comments, the repeated texts, and the review queue with its decisions in the journal.
/// </summary>
public sealed class AntispamApiTests(AntispamApi api) : IClassFixture<AntispamApi>, IAsyncLifetime
{
    private const string _longText = "Купите наш чудесный товар по самой низкой цене прямо сейчас";

    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _admin;
    private Guid _user;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "antispam-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "antispam-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(3, "antispam-admin@example.com");
        _user = await SaveConfirmedAccountAsync(4, "antispam-user@example.com");
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AnAdminKeepsTheListsAndNoOneElseDoes()
    {
        using (var refused = await SendAsync(HttpMethod.Get, "/api/v1/moderation/antispam", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var refused = await AddAsync(SpamLists.StopWord, "казино", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using var added = await AddAsync(SpamLists.StopWord, "  КАЗИИНО ", _admin);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var entry = await added.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("КАЗИИНО", "казино"), (entry.GetProperty("value").GetString(), entry.GetProperty("normalized").GetString()));
        using (var again = await AddAsync(SpamLists.StopWord, "kaзинo", _admin))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Equal(AntispamEndpoints.EntryExistsCode, await CodeOf(again));
        }

        using (var invalid = await AddAsync(SpamLists.SpamDomain, "не домен", _admin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using (var unknown = await AddAsync("nonsense", "x", _admin))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        using (var action = await SetActionAsync(SpamLists.StopWord, "delete", _admin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, action.StatusCode);
        }

        using (var action = await SetActionAsync(SpamLists.StopWord, SpamActions.Reject, _admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, action.StatusCode);
        }

        var lists = await ListsAsync();
        Assert.Equal(SpamLists.All, lists.Select(l => l.GetProperty("list").GetString()));
        Assert.Equal(
            [SpamActions.Reject, SpamActions.Reject, SpamActions.Review, SpamActions.Reject, SpamActions.Review, null],
            lists.Select(l => l.GetProperty("action").GetString()));
        Assert.Single(lists[0].GetProperty("entries").EnumerateArray());
        Assert.Contains("bit.ly", lists[2].GetProperty("builtIn").EnumerateArray().Select(v => v.GetString()));

        var id = entry.GetProperty("id").GetGuid();
        using (var removed = await SendAsync(HttpMethod.Delete, $"/api/v1/moderation/antispam/stop_word/entries/{id}", _admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        Assert.Empty((await ListsAsync())[0].GetProperty("entries").EnumerateArray());
        using (var again = await SendAsync(HttpMethod.Delete, $"/api/v1/moderation/antispam/stop_word/entries/{id}", _admin))
        {
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        }

        // Every edit of the lists leaves a line in the journal (ADR-0179); the refused ones leave none.
        Assert.Equal(
            [
                ("lifted", "antispam_entry", "stop_word", "КАЗИИНО", (Guid?)id),
                ("applied", "antispam_action", "stop_word", SpamActions.Reject, null),
                ("applied", "antispam_entry", "stop_word", "КАЗИИНО", id),
            ],
            (await JournalAsync(null)).Select(l => (
                l.GetProperty("action").GetString(),
                l.GetProperty("kind").GetString(),
                l.GetProperty("reason").GetString(),
                l.GetProperty("note").GetString(),
                l.GetProperty("sanctionId").ValueKind == JsonValueKind.Null ? null : (Guid?)l.GetProperty("sanctionId").GetGuid())));
        Assert.All(await JournalAsync(null), l => Assert.Equal(_admin, l.GetProperty("actorAccountId").GetGuid()));
    }

    [Fact]
    public async Task AStopWordToReviewPublishesThePostOutOfTheFeedsUntilApproved()
    {
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        var id = await DraftAsync(_author, "Новое Kазино", "Заходите.");

        using (var published = await PublishAsync(id, _author))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        }

        Assert.DoesNotContain(id, await FreshFeedAsync());
        using (var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _user))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        var item = Assert.Single(await QueueAsync());
        Assert.Equal(("post", id), (item.GetProperty("contentKind").GetString(), item.GetProperty("contentId").GetGuid()));
        Assert.Equal(["stop_word: казино"], item.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));

        using (var refused = await DecideAsync(item, "approve", _user))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var approved = await DecideAsync(item, "approve", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        }

        using (var twice = await DecideAsync(item, "reject", _moderator))
        {
            Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
            Assert.Equal(AntispamEndpoints.ReviewDecidedCode, await CodeOf(twice));
        }

        Assert.Contains(id, await FreshFeedAsync());
        Assert.Empty(await QueueAsync());
        var line = Assert.Single(await JournalAsync(id));
        Assert.Equal(
            ("approved", "review_post", _moderator),
            (line.GetProperty("action").GetString(), line.GetProperty("kind").GetString(),
                line.GetProperty("actorAccountId").GetGuid()));
    }

    [Fact]
    public async Task ARejectedItemDeletesThePostForSpamAndTellsTheAuthor()
    {
        (await AddAsync(SpamLists.StopWord, "ставк*", _admin)).Dispose();
        var id = await DraftAsync(_author, "Пост", "Лучшие СТАВКИ тут.");
        (await PublishAsync(id, _author)).Dispose();
        var item = Assert.Single(await QueueAsync());

        using (var rejected = await DecideAsync(item, "reject", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, rejected.StatusCode);
        }

        using (var gone = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _user))
        {
            Assert.NotEqual(HttpStatusCode.OK, gone.StatusCode);
        }

        var journal = await JournalAsync(id);
        Assert.Equal(
            [("applied", SanctionKinds.Deletion), ("rejected", "review_post")],
            journal.Select(e => (e.GetProperty("action").GetString(), e.GetProperty("kind").GetString())));
        Assert.Equal("spam", journal[0].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ASpamDomainRefusesThePostNeutrallyAtPublishingAndAtEditing()
    {
        (await AddAsync(SpamLists.SpamDomain, "https://spam.example/", _admin)).Dispose();
        var draft = await DraftAsync(_author, "Пост", "Смотрите <a href=\"https://promo.spam.example/a\">тут</a>.");

        using (var refused = await PublishAsync(draft, _author))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(SpamVerdict.SpamRejectedCode, problem.GetProperty("code").GetString());
            Assert.DoesNotContain("spam.example", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        var published = await DraftAsync(_author, "Другой", "Чистый текст.");
        (await PublishAsync(published, _author)).Dispose();
        var edit = $$"""{"title": "Другой", "body": {{PostFactory.Body("Пишите на spam.example/x.")}}}""";
        using (var refused = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{published}", _author, edit))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }

        // Moderators are checked as everyone.
        var own = await DraftAsync(_moderator, "Пост", "Тут bit.ly/x и spam.example.");
        using (var refused = await PublishAsync(own, _moderator))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }

        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task RestoringAVersionIsCheckedAsAnEdit()
    {
        var id = await DraftAsync(_author, "Пост", "Лучшее казино города.");
        (await PublishAsync(id, _author)).Dispose();
        var edit = $$"""{"title": "Пост", "body": {{PostFactory.Body("Чистый текст.")}}}""";
        (await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", _author, edit)).Dispose();
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        (await SetActionAsync(SpamLists.StopWord, SpamActions.Reject, _admin)).Dispose();

        using var restored = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/versions/1/restore", _author, "{}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, restored.StatusCode);
    }

    [Fact]
    public async Task TheCardShowsTheWholeTextAndTheAuthorsContext()
    {
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        var body = "Начало. " + new string('а', ReviewItem.ExcerptMaxLength) + " Конец про казино.";
        var earlier = await DraftAsync(_author, "Первый", "Казино рядом.");
        (await PublishAsync(earlier, _author)).Dispose();
        (await DecideAsync(Assert.Single(await QueueAsync()), "hide", _moderator)).Dispose();
        var id = await DraftAsync(_author, "Второй", body);
        (await PublishAsync(id, _author)).Dispose();
        var item = Assert.Single(await QueueAsync());
        var path = $"/api/v1/moderation/review/{item.GetProperty("id").GetGuid()}";

        using (var refused = await SendAsync(HttpMethod.Get, path, _user))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var missing = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/review/{Guid.NewGuid()}", _moderator))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using var response = await SendAsync(HttpMethod.Get, path, _moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var card = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var text = card.GetProperty("text").GetString()!;
        Assert.Contains("Второй", text, StringComparison.Ordinal);
        Assert.Contains("Конец про казино.", text, StringComparison.Ordinal);
        Assert.True(text.Length > ReviewItem.ExcerptMaxLength);
        var author = card.GetProperty("author");
        Assert.Equal(_author, author.GetProperty("id").GetGuid());
        Assert.NotEqual(JsonValueKind.Null, author.GetProperty("createdAt").ValueKind);
        Assert.Equal(1, author.GetProperty("decisions").GetProperty("hidden").GetInt32());
        Assert.Equal(0, author.GetProperty("decisions").GetProperty("approved").GetInt32());
        Assert.Contains(
            author.GetProperty("history").EnumerateArray(),
            l => l.GetProperty("action").GetString() == "hidden" && l.GetProperty("kind").GetString() == "review_post");
    }

    [Fact]
    public async Task AHiddenPostGoesBackToItsAuthorsDraftsAndAHiddenCommentStaysHidden()
    {
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        var id = await DraftAsync(_author, "Казино", "Заходите.");
        (await PublishAsync(id, _author)).Dispose();
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();
        using var held = await CommentAsync(post, _user, "Казино тут.");
        var comment = (await held.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var queue = (await QueueAsync()).ToDictionary(i => i.GetProperty("contentId").GetGuid());

        using (var refused = await DecideAsync(queue[id], "hide", _user))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var hidden = await DecideAsync(queue[id], "hide", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, hidden.StatusCode);
        }

        (await DecideAsync(queue[comment], "hide", _moderator)).Dispose();

        using (var gone = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _user))
        {
            Assert.NotEqual(HttpStatusCode.OK, gone.StatusCode);
        }

        Assert.DoesNotContain(comment, await TreeAsync(post));
        Assert.Empty(await QueueAsync());
        var journal = await JournalAsync(id);
        Assert.Equal(
            [("applied", SanctionKinds.Unpublishing), ("hidden", "review_post")],
            journal.Select(e => (e.GetProperty("action").GetString(), e.GetProperty("kind").GetString())));
        using var decided = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review?status=hidden", _moderator);
        Assert.Equal(2, (await decided.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").GetArrayLength());
    }

    // #620, ADR-0274: «Вернуть» undoes «Скрыть» of a held comment, in the journal and with a word to its author.
    [Fact]
    public async Task AModeratorReturnsACommentTheQueueHidAndTheAuthorIsTold()
    {
        var lifted = new ConcurrentQueue<PostSanctionLifted>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"antispam-tests-{Guid.NewGuid():N}",
            (_, e) => e.Handler<PostSanctionLifted>(c =>
            {
                lifted.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
            var spam = await DraftAsync(_author, "Казино", "Заходите.");
            (await PublishAsync(spam, _author)).Dispose();
            var post = await DraftAsync(_author, "Пост", "Текст.");
            (await PublishAsync(post, _author)).Dispose();
            using var held = await CommentAsync(post, _user, "Казино тут.");
            var comment = (await held.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            using var waiting = await CommentAsync(post, _user, "Ещё казино.");
            var pending = (await waiting.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            var queue = (await QueueAsync()).ToDictionary(i => i.GetProperty("contentId").GetGuid());
            (await DecideAsync(queue[comment], "hide", _moderator)).Dispose();
            (await DecideAsync(queue[spam], "hide", _moderator)).Dispose();
            Assert.DoesNotContain(comment, await TreeAsync(post));

            using (var refused = await DecideAsync(queue[comment], "restore", _user))
            {
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            }

            foreach (var other in new[] { queue[pending], queue[spam] })
            {
                using var notApplicable = await DecideAsync(other, "restore", _moderator);
                Assert.Equal(HttpStatusCode.Conflict, notApplicable.StatusCode);
                Assert.Equal(AntispamEndpoints.ReviewNotApplicableCode, await CodeOf(notApplicable));
            }

            using (var returned = await DecideAsync(queue[comment], "restore", _moderator))
            {
                Assert.Equal(HttpStatusCode.NoContent, returned.StatusCode);
            }

            using (var again = await DecideAsync(queue[comment], "restore", _moderator))
            {
                Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            }

            Assert.Contains(comment, await TreeAsync(post));
            Assert.Equal(
                [("lifted", "review_comment"), ("hidden", "review_comment")],
                (await JournalAsync(post)).Select(e => (e.GetProperty("action").GetString(), e.GetProperty("kind").GetString())));
            using (var approved = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review?status=approved", _moderator))
            {
                var item = Assert.Single((await approved.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items")
                    .EnumerateArray());
                Assert.Equal(
                    (comment, _moderator),
                    (item.GetProperty("contentId").GetGuid(), item.GetProperty("decidedBy").GetGuid()));
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (lifted.IsEmpty && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }

            await Task.Delay(300, Ct);
            var told = Assert.Single(lifted);
            Assert.Equal(
                (queue[comment].GetProperty("id").GetGuid(), _user, post, SanctionKinds.CommentDeletion, (Guid?)comment),
                (told.SanctionId, told.AuthorAccountId, told.PostId, told.Kind, told.CommentId));
        }
        finally
        {
            await endpoint.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task TheAverageTimeToADecisionIsMeasured()
    {
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        foreach (var n in new[] { 1, 2 })
        {
            var id = await DraftAsync(_author, $"Казино {n}", $"Заходите {n}.");
            (await PublishAsync(id, _author)).Dispose();
        }

        using (var refused = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review/stats", _user))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var invalid = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review/stats?days=0", _moderator))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        var before = await StatsAsync();
        Assert.Equal((2, 0, JsonValueKind.Null), (
            before.GetProperty("pending").GetInt32(), before.GetProperty("decided").GetInt32(),
            before.GetProperty("averageDecisionSeconds").ValueKind));

        var queue = await QueueAsync();
        api.Time.Advance(TimeSpan.FromMinutes(2));
        (await DecideAsync(queue[0], "approve", _moderator)).Dispose();
        api.Time.Advance(TimeSpan.FromMinutes(2));
        (await DecideAsync(queue[1], "reject", _moderator)).Dispose();

        var after = await StatsAsync();
        Assert.Equal((0, 2, 180L), (
            after.GetProperty("pending").GetInt32(), after.GetProperty("decided").GetInt32(),
            after.GetProperty("averageDecisionSeconds").GetInt64()));
        Assert.Equal(JsonValueKind.Null, after.GetProperty("oldestPendingAt").ValueKind);
    }

    [Fact]
    public async Task TheQueueIsReadByPagesOldestFirst()
    {
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        List<Guid> posts = [];
        foreach (var n in new[] { 1, 2, 3 })
        {
            var id = await DraftAsync(_author, $"Казино {n}", $"Заходите {n}.");
            (await PublishAsync(id, _author)).Dispose();
            posts.Add(id);
        }

        using var first = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review?limit=2", _moderator);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var page = await first.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        var cursor = page.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        using var second = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/review?limit=2&cursor={cursor}", _moderator);
        var rest = await second.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("nextCursor").ValueKind);
        var listed = page.GetProperty("items").EnumerateArray().Concat(rest.GetProperty("items").EnumerateArray())
            .Select(i => i.GetProperty("contentId").GetGuid()).ToList();
        Assert.Equal(posts.Order(), listed.Order());

        using var other = await SendAsync(
            HttpMethod.Get, $"/api/v1/moderation/review?status=rejected&cursor={cursor}", _moderator);
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
    }

    [Fact]
    public async Task TheSameTextTwiceIsRefusedAndFromManyAuthorsGoesToReview()
    {
        var first = await DraftAsync(_author, "Пост", _longText);
        var second = await DraftAsync(_author, "Пост", _longText);
        (await PublishAsync(first, _author)).Dispose();

        using (var refused = await PublishAsync(second, _author))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Equal(SpamVerdict.DuplicateCode, await CodeOf(refused));
        }

        // The same post edited keeps its own fingerprint: it is not a repeat of itself.
        var same = $$"""{"title": "Пост", "body": {{PostFactory.Body(_longText)}}}""";
        using (var edited = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{first}", _author, same))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        }

        // A short text is never a repeat; a long one from three authors waits for a moderator.
        Assert.Equal(HttpStatusCode.Created, await CommentStatusAsync(first, _user, "Спасибо!"));
        Assert.Equal(HttpStatusCode.Created, await CommentStatusAsync(first, _user, "Спасибо!"));
        var text = "Подпишитесь на мой канал, там всё самое интересное";
        Assert.Equal(HttpStatusCode.Created, await CommentStatusAsync(first, _user, text));
        Assert.Equal(HttpStatusCode.Created, await CommentStatusAsync(first, _moderator, text));
        Assert.Equal(HttpStatusCode.Created, await CommentStatusAsync(first, _admin, text));

        var item = Assert.Single(await QueueAsync());
        Assert.Equal((SpamContentKinds.Comment, _admin), (
            item.GetProperty("contentKind").GetString(), item.GetProperty("authorAccountId").GetGuid()));
        Assert.Equal(4, (await TreeAsync(first)).Count);
    }

    [Fact]
    public async Task AHeldCommentIsHiddenUntilApprovedAndARejectedOneStaysHidden()
    {
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();

        using var held = await CommentAsync(post, _user, "Скидки тут: https://bit.ly/abc");
        Assert.Equal(HttpStatusCode.Created, held.StatusCode);
        var heldId = (await held.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var other = await CommentAsync(post, _user, "Ещё: vk.cc/xyz");
        var otherId = (await other.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var shown = await CommentAsync(post, _user, "Обычный комментарий.");

        Assert.Single(await TreeAsync(post));
        var queue = (await QueueAsync()).ToDictionary(i => i.GetProperty("contentId").GetGuid());
        Assert.Equal(new[] { heldId, otherId }.Order(), queue.Keys.Order());
        Assert.Equal(post, queue[heldId].GetProperty("postId").GetGuid());

        (await DecideAsync(queue[heldId], "approve", _moderator)).Dispose();
        (await DecideAsync(queue[otherId], "reject", _moderator)).Dispose();

        var tree = await TreeAsync(post);
        Assert.Equal(2, tree.Count);
        Assert.Contains(heldId, tree);
        Assert.DoesNotContain(otherId, tree);
        using var decided = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review?status=rejected", _moderator);
        Assert.Equal(otherId, Assert.Single((await decided.Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("items").EnumerateArray()).GetProperty("contentId").GetGuid());
        var journal = await JournalAsync(post);
        Assert.Equal(
            [("rejected", "review_comment"), ("approved", "review_comment")],
            journal.Select(e => (e.GetProperty("action").GetString(), e.GetProperty("kind").GetString())));
    }

    // E15-16, ADR-0190: the author of a comment taken off hears the reason and the rule, not who or what queued it.
    [Fact]
    public async Task TheAuthorOfACommentTakenOffIsToldTheReasonAndTheRule()
    {
        var rejected = new ConcurrentQueue<ContentRejected>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"antispam-tests-{Guid.NewGuid():N}",
            (_, e) => e.Handler<ContentRejected>(c =>
            {
                rejected.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            var post = await DraftAsync(_author, "Пост", "Текст.");
            (await PublishAsync(post, _author)).Dispose();
            using var kept = await CommentAsync(post, _user, "Скидки тут: https://bit.ly/abc");
            using var taken = await CommentAsync(post, _user, "Ещё: vk.cc/xyz");
            var takenId = (await taken.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            var queue = (await QueueAsync()).ToDictionary(i => i.GetProperty("contentId").GetGuid());
            var item = queue[takenId];

            (await DecideAsync(queue.Single(i => i.Key != takenId).Value, "approve", _moderator)).Dispose();
            using (var decided = await DecideAsync(item, "reject", _moderator))
            {
                Assert.Equal(HttpStatusCode.NoContent, decided.StatusCode);
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (rejected.IsEmpty && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }

            await Task.Delay(300, Ct);
            var told = Assert.Single(rejected);
            Assert.Equal(
                (item.GetProperty("id").GetGuid(), _user, SpamContentKinds.Comment, (Guid?)post, (Guid?)takenId),
                (told.ItemId, told.AuthorAccountId, told.ContentKind, told.PostId, told.CommentId));
            Assert.Equal(("Спам и обман", "4"), (told.Reason, told.Rule));
        }
        finally
        {
            await endpoint.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task AnEditOfACommentToReviewIsHeldUnlessItHasReplies()
    {
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();
        using var lone = await CommentAsync(post, _user, "Первый.");
        var loneId = (await lone.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var parent = await CommentAsync(post, _user, "Второй.");
        var parentId = (await parent.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        (await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{post}/comments", _author,
            JsonSerializer.Serialize(new { text = "Ответ.", parentId }))).Dispose();

        using (var edited = await SendAsync(
            HttpMethod.Patch, $"/api/v1/comments/{loneId}", _user, JsonSerializer.Serialize(new { text = "Сюда: clck.ru/1" })))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        }

        using (var refused = await SendAsync(
            HttpMethod.Patch, $"/api/v1/comments/{parentId}", _user, JsonSerializer.Serialize(new { text = "Сюда: clck.ru/2" })))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Equal(SpamVerdict.SpamRejectedCode, await CodeOf(refused));
        }

        var tree = await TreeAsync(post);
        Assert.DoesNotContain(loneId, tree);
        Assert.Contains(parentId, tree);
        Assert.Equal(loneId, Assert.Single(await QueueAsync()).GetProperty("contentId").GetGuid());
    }

    [Fact]
    public async Task OnlyTheAuthorSeesTheirHeldPostUnderReviewUntilItIsApproved()
    {
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        var id = await DraftAsync(_author, "Новое казино", "Заходите.");

        using (var published = await PublishAsync(id, _author))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            Assert.True(await UnderReviewAsync(published));
        }

        Assert.True(await PostUnderReviewAsync(id, _author));
        Assert.False(await PostUnderReviewAsync(id, _user));
        Assert.False(await PostUnderReviewAsync(id, null));

        // An edit that the lists let through keeps the post waiting: the mark stays until a moderator decides.
        var edit = $$"""{"title": "Новое место", "body": {{PostFactory.Body("Заходите все.")}}}""";
        using (var edited = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", _author, edit))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            Assert.True(await UnderReviewAsync(edited));
        }

        (await DecideAsync(Assert.Single(await QueueAsync()), "approve", _moderator)).Dispose();

        Assert.False(await PostUnderReviewAsync(id, _author));
    }

    [Fact]
    public async Task OnlyTheAuthorSeesTheirHeldCommentUnderReviewUntilItIsApproved()
    {
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();

        using var written = await CommentAsync(post, _user, "Скидки тут: https://bit.ly/abc");
        Assert.Equal(HttpStatusCode.Created, written.StatusCode);
        var view = await written.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = view.GetProperty("id").GetGuid();
        Assert.True(view.GetProperty("underReview").GetBoolean());
        using var shown = await CommentAsync(post, _user, "Обычный комментарий.");
        Assert.False(await UnderReviewAsync(shown));

        // Hidden from the tree for everyone; the author gets it back through their own comments, marked.
        Assert.DoesNotContain(id, await TreeAsync(post));
        var mine = await MineAsync(post, _user);
        Assert.DoesNotContain(id, mine.GetProperty("ids").EnumerateArray().Select(i => i.GetGuid()));
        var held = Assert.Single(mine.GetProperty("held").EnumerateArray());
        Assert.Equal(
            (id, true, "Скидки тут: https://bit.ly/abc"),
            (held.GetProperty("id").GetGuid(), held.GetProperty("underReview").GetBoolean(),
                held.GetProperty("text").GetString()));
        Assert.Empty((await MineAsync(post, _author)).GetProperty("held").EnumerateArray());

        (await DecideAsync(Assert.Single(await QueueAsync()), "approve", _moderator)).Dispose();

        Assert.Empty((await MineAsync(post, _user)).GetProperty("held").EnumerateArray());
        var comments = (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{post}/comments", Ct))
            .GetProperty("comments").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetGuid());
        Assert.False(comments[id].GetProperty("underReview").GetBoolean());
    }

    [Fact]
    public async Task AListToFlagPublishesThePostVisibleAndQueuesItAndARejectionDeletesIt()
    {
        (await SetActionAsync(SpamLists.StopWord, SpamActions.Flag, _admin)).Dispose();
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        var id = await DraftAsync(_author, "Новое казино", "Заходите.");

        using (var published = await PublishAsync(id, _author))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            Assert.False(await UnderReviewAsync(published));
        }

        Assert.Contains(id, await FreshFeedAsync());
        await using (var scope = api.Services.CreateAsyncScope())
        {
            Assert.DoesNotContain(id, await scope.ServiceProvider.GetRequiredService<IHeldContent>().HeldPostsAsync(Ct));
        }

        var item = Assert.Single(await QueueAsync());
        Assert.Equal(("post", id, false), (
            item.GetProperty("contentKind").GetString(), item.GetProperty("contentId").GetGuid(),
            item.GetProperty("held").GetBoolean()));

        using (var rejected = await DecideAsync(item, "reject", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, rejected.StatusCode);
        }

        using (var gone = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _user))
        {
            Assert.NotEqual(HttpStatusCode.OK, gone.StatusCode);
        }

        Assert.Equal(
            [("applied", SanctionKinds.Deletion), ("rejected", "review_post")],
            (await JournalAsync(id)).Select(e => (e.GetProperty("action").GetString(), e.GetProperty("kind").GetString())));
    }

    [Fact]
    public async Task AFlaggedPostThatAListToReviewMatchesLaterLeavesTheFeeds()
    {
        (await SetActionAsync(SpamLists.StopWord, SpamActions.Flag, _admin)).Dispose();
        (await AddAsync(SpamLists.StopWord, "казино", _admin)).Dispose();
        var id = await DraftAsync(_author, "Новое казино", "Заходите.");
        (await PublishAsync(id, _author)).Dispose();
        Assert.Contains(id, await FreshFeedAsync());

        var edit = $$"""{"title": "Новое казино", "body": {{PostFactory.Body("Скидки: bit.ly/x")}}}""";
        using (var edited = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", _author, edit))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        }

        Assert.DoesNotContain(id, await FreshFeedAsync());
        Assert.True(Assert.Single(await QueueAsync()).GetProperty("held").GetBoolean());
    }

    [Fact]
    public async Task AFlaggedCommentStaysVisibleIsDeletedOnRejectionAndIsNeverHidden()
    {
        (await SetActionAsync(SpamLists.Shortener, SpamActions.Flag, _admin)).Dispose();
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();
        using var lone = await CommentAsync(post, _user, "Скидки тут: https://bit.ly/abc");
        Assert.Equal(HttpStatusCode.Created, lone.StatusCode);
        var loneView = await lone.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var loneId = loneView.GetProperty("id").GetGuid();
        // Flagged, not held: no «На проверке» for its author (ADR-0181, ADR-0183).
        Assert.False(loneView.GetProperty("underReview").GetBoolean());
        using var parent = await CommentAsync(post, _user, "Ещё: vk.cc/xyz");
        var parentId = (await parent.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        (await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{post}/comments", _author,
            JsonSerializer.Serialize(new { text = "Ответ.", parentId }))).Dispose();
        using var kept = await CommentAsync(post, _user, "И тут: clck.ru/1");
        var keptId = (await kept.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        // Visible meanwhile; an edit of a flagged comment with replies is not refused, as nothing is hidden.
        var tree = await TreeAsync(post);
        Assert.Contains(loneId, tree);
        Assert.Contains(parentId, tree);
        Assert.Contains(keptId, tree);
        using (var edited = await SendAsync(
            HttpMethod.Patch, $"/api/v1/comments/{parentId}", _user, JsonSerializer.Serialize(new { text = "Сюда: clck.ru/2" })))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        }

        var queue = (await QueueAsync()).ToDictionary(i => i.GetProperty("contentId").GetGuid());
        Assert.Equal(new[] { loneId, parentId, keptId }.Order(), queue.Keys.Order());
        Assert.All(queue.Values, i => Assert.False(i.GetProperty("held").GetBoolean()));

        using (var hidden = await DecideAsync(queue[loneId], "hide", _moderator))
        {
            Assert.Equal(HttpStatusCode.Conflict, hidden.StatusCode);
            Assert.Equal(AntispamEndpoints.ReviewNotApplicableCode, await CodeOf(hidden));
        }

        foreach (var (id, decision) in new[] { (loneId, "reject"), (parentId, "reject"), (keptId, "approve") })
        {
            using var decided = await DecideAsync(queue[id], decision, _moderator);
            Assert.Equal(HttpStatusCode.NoContent, decided.StatusCode);
        }

        // The lone one is gone, the one with a reply stays as its stub without its text, the approved one as it was.
        var comments = (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{post}/comments", Ct))
            .GetProperty("comments").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetGuid());
        Assert.DoesNotContain(loneId, comments.Keys);
        Assert.True(comments[parentId].GetProperty("deleted").GetBoolean());
        Assert.Equal("И тут: clck.ru/1", comments[keptId].GetProperty("text").GetString());
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task ObsceneWordsAreRefusedAndInsultsGoToReviewByDefault()
    {
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();

        using (var refused = await CommentAsync(post, _user, "Ну и п*здец тут"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Equal(SpamVerdict.SpamRejectedCode, await CodeOf(refused));
        }

        using var insult = await CommentAsync(post, _user, "Автор — д е б и л");
        Assert.Equal(HttpStatusCode.Created, insult.StatusCode);
        var insultId = (await insult.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, await CommentStatusAsync(post, _user, "Застрахуй машину, пока не поздно."));

        var item = Assert.Single(await QueueAsync());
        Assert.Equal(insultId, item.GetProperty("contentId").GetGuid());
        Assert.Equal(["insult: дебил*"], item.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Single(await TreeAsync(post));

        using (var draft = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", _author,
            JsonSerializer.Serialize(new { title = "Хуйня", body = JsonDocument.Parse(PostFactory.Body("Текст.")).RootElement })))
        {
            var id = (await draft.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            using var published = await PublishAsync(id, _author);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, published.StatusCode);
        }
    }

    [Fact]
    public async Task AnAdminExtendsTheVocabularyAndItsExceptionsAndSetsTheirActions()
    {
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();

        using (var added = await AddAsync(SpamLists.Insult, "Балбес*", _admin))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
            Assert.Equal("балбес*", (await added.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("normalized").GetString());
        }

        using (var invalid = await AddAsync(SpamLists.Profanity, "два слова", _admin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using (var none = await SetActionAsync(SpamLists.ProfanityAllow, SpamActions.Reject, _admin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        }

        (await SetActionAsync(SpamLists.Insult, SpamActions.Reject, _admin)).Dispose();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await CommentStatusAsync(post, _user, "Ты балбесина"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await CommentStatusAsync(post, _user, "Ты лох"));

        (await AddAsync(SpamLists.ProfanityAllow, "лох", _admin)).Dispose();
        Assert.Equal(HttpStatusCode.Created, await CommentStatusAsync(post, _user, "Лох — это кустарник"));

        var lists = (await ListsAsync()).ToDictionary(l => l.GetProperty("list").GetString()!);
        Assert.Contains("*хуй*", lists[SpamLists.Profanity].GetProperty("builtIn").EnumerateArray().Select(v => v.GetString()));
        Assert.Contains("*страху*", lists[SpamLists.ProfanityAllow].GetProperty("builtIn").EnumerateArray().Select(v => v.GetString()));
    }

    [Fact]
    public async Task AGuestCommentIsCheckedByTheVocabularyFilterWithoutAnAuthor()
    {
        var post = await DraftAsync(_author, "Пост", "Текст.");
        (await PublishAsync(post, _author)).Dispose();
        await using var scope = api.Services.CreateAsyncScope();
        var spam = scope.ServiceProvider.GetRequiredService<ISpamCheck>();

        var obscene = await spam.CheckAsync(
            new SpamCheckRequest(SpamContentKinds.Comment, Guid.NewGuid(), post, SpamCheckRequest.GuestAuthor, "Бл@ть", []), Ct);
        var insult = await spam.CheckAsync(
            new SpamCheckRequest(SpamContentKinds.Comment, Guid.NewGuid(), post, SpamCheckRequest.GuestAuthor, "Идиот", []), Ct);
        var clean = await spam.CheckAsync(
            new SpamCheckRequest(SpamContentKinds.Comment, Guid.NewGuid(), post, SpamCheckRequest.GuestAuthor, _longText, []), Ct);

        Assert.True(obscene.IsRejected);
        Assert.True(insult.IsHeld);
        Assert.Equal(SpamVerdictKind.Clean, clean.Kind);
        Assert.Equal(Guid.Empty, Assert.Single(await QueueAsync()).GetProperty("authorAccountId").GetGuid());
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

    private static async Task<bool> UnderReviewAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("underReview").GetBoolean();

    private async Task<bool> PostUnderReviewAsync(Guid post, Guid? reader)
    {
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}", reader);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        return await UnderReviewAsync(read);
    }

    private async Task<JsonElement> MineAsync(Guid post, Guid reader)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/comments/mine", reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<HttpStatusCode> CommentStatusAsync(Guid post, Guid author, string text)
    {
        using var response = await CommentAsync(post, author, text);
        return response.StatusCode;
    }

    private async Task<Guid> DraftAsync(Guid author, string title, string text)
    {
        var input = JsonSerializer.Serialize(new { title, body = JsonDocument.Parse(PostFactory.Body(text)).RootElement });
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> PublishAsync(Guid post, Guid author) =>
        SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/publish", author);

    private Task<HttpResponseMessage> CommentAsync(Guid post, Guid author, string text) =>
        SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/comments", author, JsonSerializer.Serialize(new { text }));

    private Task<HttpResponseMessage> AddAsync(string list, string value, Guid by) =>
        SendAsync(HttpMethod.Post, $"/api/v1/moderation/antispam/{list}/entries", by, JsonSerializer.Serialize(new { value }));

    private Task<HttpResponseMessage> SetActionAsync(string list, string action, Guid by) =>
        SendAsync(HttpMethod.Put, $"/api/v1/moderation/antispam/settings/{list}", by, JsonSerializer.Serialize(new { action }));

    private Task<HttpResponseMessage> DecideAsync(JsonElement item, string decision, Guid by) =>
        SendAsync(HttpMethod.Post, $"/api/v1/moderation/review/{item.GetProperty("id").GetGuid()}/{decision}", by);

    private async Task<List<JsonElement>> ListsAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/antispam", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<List<JsonElement>> QueueAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review", _moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()];
    }

    private async Task<JsonElement> StatsAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review/stats", _moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<List<JsonElement>> JournalAsync(Guid? post)
    {
        using var response = await SendAsync(
            HttpMethod.Get, post is { } id ? $"/api/v1/moderation/journal?postId={id}" : "/api/v1/moderation/journal", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<List<Guid>> TreeAsync(Guid post) =>
        [.. (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{post}/comments", Ct)).GetProperty("comments")
            .EnumerateArray().Select(c => c.GetProperty("id").GetGuid())];

    private async Task<List<Guid>> FreshFeedAsync() =>
        [.. (await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh?limit=50", Ct)).GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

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

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
