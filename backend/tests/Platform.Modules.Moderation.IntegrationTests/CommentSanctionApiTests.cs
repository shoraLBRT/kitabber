using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Comments;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-04b (FR-MOD, ADR-0225) on a real database: a moderator deletes a comment or hides it with its replies, with a
/// reason; it leaves every read and the sanction lifted brings it back exactly; what the author or the post's author
/// deleted for good stays deleted; the rights are those of the platform's moderators everywhere and of a topic's staff in
/// their topic; everything is journaled, told to the author and appealed.
/// </summary>
public sealed class CommentSanctionApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private const string _deletion = SanctionKinds.CommentDeletion;
    private const string _hiding = SanctionKinds.CommentThreadHiding;

    private HttpClient _client = null!;
    private Guid _author;
    private Guid _commenter;
    private Guid _other;
    private Guid _owner;
    private Guid _topicModerator;
    private Guid _moderator;
    private Guid _second;
    private Guid _admin;
    private Guid _blog;
    private Guid _topic;
    private Guid _otherTopic;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "cs-author@example.com");
        _commenter = await SaveConfirmedAccountAsync(2, "cs-commenter@example.com");
        _other = await SaveConfirmedAccountAsync(3, "cs-other@example.com");
        _owner = await SaveConfirmedAccountAsync(4, "cs-owner@example.com");
        _topicModerator = await SaveConfirmedAccountAsync(5, "cs-topic-moderator@example.com");
        _moderator = await SaveConfirmedAccountAsync(6, "cs-moderator@example.com");
        _second = await SaveConfirmedAccountAsync(7, "cs-second@example.com");
        _admin = await SaveConfirmedAccountAsync(8, "cs-admin@example.com");
        var now = api.Time.GetUtcNow();
        var personal = Subsite.CreatePersonal(_author, now);
        var commenters = Subsite.CreatePersonal(_commenter, now);
        var topic = Subsite.CreateTopic("Кошки", "cats", _owner, now);
        var other = Subsite.CreateTopic("Собаки", "dogs", _other, now);
        (_blog, _topic, _otherTopic) = (commenters.Id, topic.Id, other.Id);
        await api.SaveAsync<BlogsDbContext>(personal, commenters, topic, other);
        await api.SaveAsync<BlogsDbContext>(
            new TopicModerator { SubsiteId = _topic, AccountId = _topicModerator, AppointedAt = now });
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_second, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(_deletion)]
    [InlineData(_hiding)]
    public async Task ASanctionedCommentIsGoneFromEveryReadAndComesBackExactly(string kind)
    {
        var post = await PublishedAsync(null);
        var picture = MediaFile.Create(_commenter, FileFormats.Png, 1000, StorageKeys.NewOriginal(), "file", api.Time.GetUtcNow());
        await api.SaveAsync<MediaDbContext>(picture);
        await VisitAsync(post);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        var id = await CommentAsync(post, "Плохие слова", null, _commenter, new[] { new { media = picture.Id, width = 10, height = 10 } });
        await OkAsync(HttpMethod.Put, $"/api/v1/comments/{id}/pin", _author);
        await OkAsync(HttpMethod.Put, $"/api/v1/comments/{id}/reaction", _other, """{"kind": "heart"}""");
        await OkAsync(HttpMethod.Put, $"/api/v1/comments/{id}/bookmark", _other);
        var before = await TreeAsync(post);
        Assert.True(before[0].GetProperty("pinned").GetBoolean());
        var reads = Reads(post);
        foreach (var (name, read) in reads)
        {
            Assert.True((await read()).Contains(id.ToString(), StringComparison.Ordinal), $"{name} shows it before");
        }

        using (var put = await PutAsync(id, kind, _moderator, "abuse", "Без травли"))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        }

        foreach (var (name, read) in reads)
        {
            Assert.False((await read()).Contains(id.ToString(), StringComparison.Ordinal), $"{name} still shows it");
        }

        foreach (var path in new[] { $"/api/v1/comments/{id}/branch", $"/api/v1/comments/{id}/place" })
        {
            foreach (var reader in new Guid?[] { null, _commenter, _moderator })
            {
                using var read = await SendAsync(HttpMethod.Get, path, reader);
                Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
            }
        }

        // The author does not get around it: neither an edit, nor a deletion, nor a reply finds the comment.
        using (var edit = await SendAsync(HttpMethod.Patch, $"/api/v1/comments/{id}", _commenter, """{"text": "Снова"}"""))
        using (var delete = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{id}", _commenter))
        using (var pin = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{id}/pin", _author))
        using (var reply = await TryCommentAsync(post, "Ответ", id, _commenter))
        {
            Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
            Assert.True(pin.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict);
            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        }

        // The picture may come back with the comment, so the cleanup of unused files leaves it (ADR-0193).
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var references = scope.ServiceProvider.GetServices<IMediaReferences>().OfType<CommentMediaReferences>().FirstOrDefault()
                ?? new CommentMediaReferences(scope.ServiceProvider.GetRequiredService<CommentsDbContext>());
            Assert.Contains(picture.Id, await references.FindReferencedAsync([picture.Id], Ct));
        }

        var held = Assert.Single(await SanctionsAsync(post, _second));
        Assert.Equal((id, kind, "abuse", "Без травли", "Плохие слова"), (
            held.GetProperty("commentId").GetGuid(), held.GetProperty("kind").GetString(),
            held.GetProperty("reason").GetString(), held.GetProperty("note").GetString(),
            held.GetProperty("text").GetString()));

        await LiftAsync(id, kind, _second, HttpStatusCode.NoContent);

        Assert.Equal(before[0].GetRawText(), Assert.Single(await TreeAsync(post)).GetRawText());
        foreach (var (name, read) in reads)
        {
            Assert.True((await read()).Contains(id.ToString(), StringComparison.Ordinal), $"{name} shows it again");
        }

        Assert.Empty(await SanctionsAsync(post, _second));
        Assert.Equal(
            [("lifted", kind, id, _second), ("applied", kind, id, _moderator)],
            (await JournalAsync($"postId={post}")).Select(e => (
                e.GetProperty("action").GetString(), e.GetProperty("kind").GetString(),
                e.GetProperty("commentId").GetGuid(), e.GetProperty("actorAccountId").GetGuid())));
    }

    [Fact]
    public async Task ADeletedCommentWithRepliesIsTheirStubAndAHiddenOneTakesThemAlong()
    {
        var post = await PublishedAsync(null);
        var root = await CommentAsync(post, "Корень", null, _commenter);
        var reply = await CommentAsync(post, "Ответ", root, _other);
        var deeper = await CommentAsync(post, "Глубже", reply, _commenter);
        var aside = await CommentAsync(post, "Рядом", null, _other);

        (await PutAsync(root, _deletion, _moderator, "spam")).Dispose();
        var tree = await TreeAsync(post);
        Assert.Equal([root, reply, deeper, aside], tree.Select(IdOf));
        Assert.True(tree[0].GetProperty("deleted").GetBoolean());
        Assert.Equal(string.Empty, tree[0].GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, tree[0].GetProperty("authorAccountId").ValueKind);

        // Nested threads: each is shown again only when no thread around it is hidden.
        (await PutAsync(deeper, _hiding, _moderator, "spam")).Dispose();
        (await PutAsync(reply, _hiding, _moderator, "spam")).Dispose();
        Assert.Equal([aside], (await TreeAsync(post)).Select(IdOf));
        await LiftAsync(deeper, _hiding, _moderator, HttpStatusCode.NoContent);
        Assert.Equal([aside], (await TreeAsync(post)).Select(IdOf));
        (await PutAsync(deeper, _hiding, _moderator, "spam")).Dispose();
        await LiftAsync(reply, _hiding, _moderator, HttpStatusCode.NoContent);
        Assert.Equal([root, reply, aside], (await TreeAsync(post)).Select(IdOf));
        await LiftAsync(deeper, _hiding, _moderator, HttpStatusCode.NoContent);
        await LiftAsync(root, _deletion, _moderator, HttpStatusCode.NoContent);

        tree = await TreeAsync(post);
        Assert.Equal([root, reply, deeper, aside], tree.Select(IdOf));
        Assert.Equal([2, 1, 0, 0], tree.Select(c => c.GetProperty("replies").GetInt32()));
        Assert.Equal(["Корень", "Ответ", "Глубже", "Рядом"], tree.Select(c => c.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task WhatThePeopleDeletedThemselvesDoesNotComeBack()
    {
        var post = await PublishedAsync(null);
        var root = await CommentAsync(post, "Корень", null, _commenter);
        var reply = await CommentAsync(post, "Ответ", root, _other);
        (await PutAsync(reply, _deletion, _moderator, "spam")).Dispose();

        // The author deletes the comment above a sanctioned reply: nothing is seen, the place of the reply is kept.
        await OkAsync(HttpMethod.Delete, $"/api/v1/comments/{root}", _commenter);
        Assert.Empty(await TreeAsync(post));
        using (var deleted = await PutAsync(root, _deletion, _moderator, "spam"))
        {
            Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
            Assert.Equal(CommentSanctionEndpoints.CommentDeletedCode, await CodeOf(deleted));
        }

        await LiftAsync(reply, _deletion, _moderator, HttpStatusCode.NoContent);
        var tree = await TreeAsync(post);
        Assert.Equal([(root, true), (reply, false)], tree.Select(c => (IdOf(c), c.GetProperty("deleted").GetBoolean())));

        // The post's author deletes the whole thread with a sanctioned reply in it: the undo brings nothing back.
        (await PutAsync(reply, _hiding, _moderator, "spam")).Dispose();
        var next = await CommentAsync(post, "Другой корень", null, _commenter);
        var under = await CommentAsync(post, "Ответ под ним", next, _other);
        (await PutAsync(under, _hiding, _moderator, "spam")).Dispose();
        await OkAsync(HttpMethod.Delete, $"/api/v1/comments/{next}/thread", _author);
        await LiftAsync(under, _hiding, _moderator, HttpStatusCode.NoContent);
        Assert.Empty(await TreeAsync(post));
    }

    [Fact]
    public async Task AnEditUnderWayDoesNotWriteOverTheSanction()
    {
        var post = await PublishedAsync(null);
        var id = await CommentAsync(post, "Было", null, _commenter);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommentsDbContext>();
        var read = await db.Comments.SingleAsync(c => c.Id == id, Ct);

        (await PutAsync(id, _deletion, _moderator, "spam")).Dispose();
        read.Edit("Обход", api.Time.GetUtcNow());

        Assert.False(await db.TrySaveAsync(Ct));
        Assert.Empty(await TreeAsync(post));
        await LiftAsync(id, _deletion, _moderator, HttpStatusCode.NoContent);
        Assert.Equal("Было", Assert.Single(await TreeAsync(post)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task APinPutMeanwhileStays()
    {
        var post = await PublishedAsync(null);
        var first = await CommentAsync(post, "Первый", null, _commenter);
        var second = await CommentAsync(post, "Второй", null, _other);
        foreach (var kind in SanctionKinds.OfComments)
        {
            await OkAsync(HttpMethod.Put, $"/api/v1/comments/{first}/pin", _author);
            (await PutAsync(first, kind, _moderator, "spam")).Dispose();
            await OkAsync(HttpMethod.Put, $"/api/v1/comments/{second}/pin", _author);
            await LiftAsync(first, kind, _moderator, HttpStatusCode.NoContent);

            Assert.Equal(
                [(second, true), (first, false)],
                (await TreeAsync(post)).Select(c => (IdOf(c), c.GetProperty("pinned").GetBoolean())));
        }
    }

    [Fact]
    public async Task OfTwoModeratorsAtOnceOnePutsAndOneLifts()
    {
        var post = await PublishedAsync(null);
        var id = await CommentAsync(post, "Комментарий", null, _commenter);
        foreach (var kind in SanctionKinds.OfComments)
        {
            var puts = await Task.WhenAll(PutAsync(id, kind, _moderator, "spam"), PutAsync(id, kind, _second, "abuse"));
            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], puts.Select(p => p.StatusCode).Order());
            Assert.Equal(
                ModerationEndpoints.AlreadyAppliedCode,
                await CodeOf(puts.Single(p => p.StatusCode == HttpStatusCode.Conflict)));
            var lifts = await Task.WhenAll(
                SendAsync(HttpMethod.Delete, PathOf(id, kind), _moderator),
                SendAsync(HttpMethod.Delete, PathOf(id, kind), _second));
            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], lifts.Select(p => p.StatusCode).Order());
            Assert.Equal("Комментарий", Assert.Single(await TreeAsync(post)).GetProperty("text").GetString());
            Array.ForEach([.. puts, .. lifts], r => r.Dispose());
        }

        Assert.Equal(4, (await JournalAsync($"postId={post}")).Count);
    }

    [Fact]
    public async Task ATopicsStaffModeratesOnlyItsTopicAndLiftsOnlyItsOwnSanctions()
    {
        var inTopic = await PublishedAsync(_topic);
        var elsewhere = await PublishedAsync(_otherTopic);
        var personal = await PublishedAsync(null);
        var comment = await CommentAsync(inTopic, "В теме", null, _commenter);
        var foreign = await CommentAsync(elsewhere, "В другой теме", null, _commenter);
        var atHome = await CommentAsync(personal, "В блоге", null, _commenter);
        foreach (var kind in SanctionKinds.OfComments)
        {
            foreach (var (id, by) in new[]
            {
                (comment, _commenter), (comment, _author), (comment, _other), (foreign, _topicModerator),
                (foreign, _owner), (atHome, _topicModerator), (atHome, _author),
            })
            {
                using var refused = await PutAsync(id, kind, by, "spam");
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                Assert.Equal(ModerationEndpoints.NotTopicStaffCode, await CodeOf(refused));
            }

            using (var guest = await PutAsync(comment, kind, null, "spam"))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
            }

            // The topic's staff put it and lift it; another topic's and a reader do not.
            using (var put = await PutAsync(comment, kind, _topicModerator, "other", "Не про кошек"))
            {
                Assert.Equal(HttpStatusCode.Created, put.StatusCode);
            }

            Assert.Single(await SanctionsAsync(inTopic, _owner));
            await LiftAsync(comment, kind, _commenter, HttpStatusCode.Forbidden);
            await LiftAsync(comment, kind, _other, HttpStatusCode.Forbidden);
            await LiftAsync(comment, kind, _owner, HttpStatusCode.NoContent);

            // What the platform took off the topic's staff neither sees nor brings back.
            (await PutAsync(comment, kind, _moderator, "illegal")).Dispose();
            Assert.Empty(await SanctionsAsync(inTopic, _owner));
            Assert.Single(await SanctionsAsync(inTopic, _second));
            await LiftAsync(comment, kind, _owner, HttpStatusCode.Forbidden);
            await LiftAsync(comment, kind, _second, HttpStatusCode.NoContent);
            await LiftAsync(comment, kind, _second, HttpStatusCode.NotFound);
        }

        Assert.Equal(8, (await JournalAsync($"topicId={_topic}")).Count);
        foreach (var (reader, allowed) in new[]
        {
            (_owner, true), (_topicModerator, true), (_moderator, true), (_commenter, false), (_author, false),
        })
        {
            Assert.Equal(allowed, (await AccessAsync(inTopic, reader)).GetProperty("allowed").GetBoolean());
        }

        using (var ban = await SendAsync(
            HttpMethod.Put, $"/api/v1/moderation/accounts/{_topicModerator}/bans/general", _moderator, """{"reason": "abuse"}"""))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
        }

        using var banned = await PutAsync(comment, _deletion, _topicModerator, "spam");
        Assert.Equal(HttpStatusCode.Forbidden, banned.StatusCode);
    }

    [Fact]
    public async Task ASanctionNeedsAReasonAndAComment()
    {
        var post = await PublishedAsync(null);
        var id = await CommentAsync(post, "Комментарий", null, _commenter);
        foreach (var (reason, note) in new[] { ("unknown", null), ("other", (string?)null) })
        {
            using var refused = await PutAsync(id, _deletion, _moderator, reason, note);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        using (var missing = await PutAsync(Guid.NewGuid(), _deletion, _moderator, "spam"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal(CommentSanctionEndpoints.CommentNotFoundCode, await CodeOf(missing));
        }

        // One the antispam holds is decided in the review queue.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.HeldAt, c => c.CreatedAt), Ct);
        }

        using var held = await PutAsync(id, _deletion, _moderator, "spam");
        Assert.Equal(HttpStatusCode.Conflict, held.StatusCode);
        Assert.Empty(await JournalAsync($"postId={post}"));
        Assert.Empty(await SanctionsAsync(post, _moderator));
    }

    [Fact]
    public async Task AHeldReplyApprovedInAHiddenThreadWaitsForTheThread()
    {
        var post = await PublishedAsync(null);
        var root = await CommentAsync(post, "Корень", null, _commenter);
        var reply = await CommentAsync(post, "Ответ", root, _other);
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments.Where(c => c.Id == reply)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.HeldAt, c => c.CreatedAt), Ct);
        (await PutAsync(root, _hiding, _moderator, "spam")).Dispose();

        Assert.True(await scope.ServiceProvider.GetRequiredService<ICommentModeration>().ApproveAsync(reply, Ct));

        Assert.Empty(await TreeAsync(post));
        await LiftAsync(root, _hiding, _moderator, HttpStatusCode.NoContent);
        Assert.Equal([root, reply], (await TreeAsync(post)).Select(IdOf));
    }

    [Fact]
    public async Task AGuestCommentIsSanctionedWithNoOneToTell()
    {
        var post = await PublishedAsync(null);
        var guest = Comment.CreateGuest(
            post, null, new GuestAuthor("Гость", null),
            new CommentSource("channel", "1", null, api.Time.GetUtcNow()),
            "Из Telegram", api.Time.GetUtcNow());
        await api.SaveAsync<CommentsDbContext>(guest);

        using (var put = await PutAsync(guest.Id, _deletion, _moderator, "spam"))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        }

        Assert.Empty(await TreeAsync(post));
        await LiftAsync(guest.Id, _deletion, _moderator, HttpStatusCode.NoContent);
        Assert.Equal("Из Telegram", Assert.Single(await TreeAsync(post)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task APlatformModeratorErasesAGuestCommentOnRequestForGood()
    {
        // E19-18 (ADR-0256): the comment's author asked; the text, the name and the links go, the replies stay.
        var post = await PublishedAsync(_topic);
        var now = api.Time.GetUtcNow();
        var guest = Comment.CreateGuest(
            post, null, new GuestAuthor("Иван Гость", new Uri("https://t.me/ivan_guest")),
            new CommentSource("-100500", "11", new Uri("https://t.me/c/500/11"), now), "Удалите мой комментарий", now);
        await api.SaveAsync<CommentsDbContext>(guest);
        var reply = Comment.CreateGuest(
            post, guest, new GuestAuthor("Другой гость", null), new CommentSource("-100500", "12", null, now), "Ответ", now);
        await api.SaveAsync<CommentsDbContext>(reply);
        var native = await CommentAsync(post, "Свой комментарий", null, _commenter);
        const string note = "Письмо на адрес для запросов от 10.12, автор подтвердил аккаунт ответом боту";

        Assert.True((await AccessAsync(post, _moderator)).GetProperty("erasesGuests").GetBoolean());
        Assert.False((await AccessAsync(post, _owner)).GetProperty("erasesGuests").GetBoolean());
        using (var anonymous = await EraseAsync(guest.Id, null, note))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        foreach (var by in new[] { _owner, _topicModerator, _commenter })
        {
            // A request about personal data is the platform's to answer, not a topic's staff.
            using var refused = await EraseAsync(guest.Id, by, note);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var bare = await EraseAsync(guest.Id, _moderator, "  "))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bare.StatusCode);
        }

        using (var own = await EraseAsync(native, _moderator, note))
        {
            Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
            Assert.Equal(CommentSanctionEndpoints.NotGuestCode, await CodeOf(own));
        }

        using (var missing = await EraseAsync(Guid.NewGuid(), _moderator, note))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var erased = await EraseAsync(guest.Id, _moderator, note))
        {
            Assert.Equal(HttpStatusCode.NoContent, erased.StatusCode);
        }

        using (var again = await EraseAsync(guest.Id, _moderator, note))
        {
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        }

        var tree = await TreeAsync(post);
        var stub = tree.Single(c => IdOf(c) == guest.Id);
        Assert.True(stub.GetProperty("deleted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, stub.GetProperty("guest").ValueKind);
        Assert.Equal("Ответ", tree.Single(c => IdOf(c) == reply.Id).GetProperty("text").GetString());
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments
                .IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == guest.Id, Ct);
            Assert.Equal(
                (string.Empty, (string?)string.Empty, (string?)null, (string?)null, "-100500", "11"),
                (stored.Text, stored.GuestName, stored.GuestUrl, stored.SourceUrl, stored.SourceChannel, stored.SourceMessage));
        }

        var line = Assert.Single(await JournalAsync($"postId={post}"));
        Assert.Equal(("guest_comment_erasure", note), (line.GetProperty("kind").GetString(), line.GetProperty("note").GetString()));
    }

    [Theory]
    [InlineData(_deletion)]
    [InlineData(_hiding)]
    public async Task TheAuthorAppealsAndAnOverturnBringsTheCommentBack(string kind)
    {
        var post = await PublishedAsync(_topic);
        var id = await CommentAsync(post, "Спорные слова", null, _commenter);
        (await PutAsync(id, kind, _topicModerator, "abuse")).Dispose();

        var mine = Assert.Single(await ListAsync("/api/v1/moderation/appeals/mine", _commenter));
        Assert.Equal((kind, post, id, "Спорные слова"), (
            mine.GetProperty("kind").GetString(), mine.GetProperty("postId").GetGuid(),
            mine.GetProperty("commentId").GetGuid(), mine.GetProperty("commentText").GetString()));
        var subjectId = mine.GetProperty("subjectId").GetGuid();
        await OkAsync(
            HttpMethod.Post, "/api/v1/moderation/appeals", _commenter,
            JsonSerializer.Serialize(new { subject = "sanction", subjectId, text = "Это цитата" }));
        var queued = Assert.Single(await ListAsync("/api/v1/moderation/appeals", _moderator));
        Assert.Equal("Спорные слова", queued.GetProperty("commentText").GetString());

        await OkAsync(
            HttpMethod.Post, $"/api/v1/moderation/appeals/{queued.GetProperty("id").GetGuid()}/decision", _moderator,
            """{"outcome": "overturned"}""");

        Assert.Equal("Спорные слова", Assert.Single(await TreeAsync(post)).GetProperty("text").GetString());
        Assert.Empty(await SanctionsAsync(post, _moderator));
        Assert.Equal(
            ["appeal", kind, kind],
            (await JournalAsync($"postId={post}")).Select(e => e.GetProperty("kind").GetString()).Order());
    }

    [Fact]
    public async Task TheAuthorIsToldOfTheReasonAndOfTheReturn()
    {
        var sanctioned = new ConcurrentQueue<PostSanctioned>();
        var lifted = new ConcurrentQueue<PostSanctionLifted>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"comment-sanction-tests-{Guid.NewGuid():N}",
            (_, e) =>
            {
                e.Handler<PostSanctioned>(c =>
                {
                    sanctioned.Enqueue(c.Message);
                    return Task.CompletedTask;
                });
                e.Handler<PostSanctionLifted>(c =>
                {
                    lifted.Enqueue(c.Message);
                    return Task.CompletedTask;
                });
            });
        await endpoint.Ready;
        try
        {
            var post = await PublishedAsync(null);
            var id = await CommentAsync(post, "Комментарий", null, _commenter);
            (await PutAsync(id, _deletion, _moderator, "abuse", "Без травли")).Dispose();
            await LiftAsync(id, _deletion, _moderator, HttpStatusCode.NoContent);

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((sanctioned.IsEmpty || lifted.IsEmpty) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }

            var put = Assert.Single(sanctioned);
            Assert.Equal(
                (post, id, _commenter, _deletion, "Оскорбления и травля", "Без травли", "2"),
                (put.PostId, put.CommentId!.Value, put.AuthorAccountId, put.Kind, put.Reason, put.Note, put.Rule));
            var off = Assert.Single(lifted);
            Assert.Equal((put.SanctionId, id, _commenter), (off.SanctionId, off.CommentId!.Value, off.AuthorAccountId));
        }
        finally
        {
            await endpoint.StopAsync(Ct);
        }
    }

    // Every read that names a comment, as one who opens it sees it.
    private Dictionary<string, Func<Task<string>>> Reads(Guid post) => new()
    {
        ["the tree"] = () => TextAsync($"/api/v1/posts/{post}/comments", null),
        ["the tree of a moderator"] = () => TextAsync($"/api/v1/posts/{post}/comments?sort=date", _moderator),
        ["the author's own"] = () => TextAsync($"/api/v1/posts/{post}/comments/mine", _commenter),
        ["the new since the last visit"] = async () =>
        {
            // Asking moves the visit on, so it is put back for the next read.
            var text = await (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/comments/visit", _other))
                .Content.ReadAsStringAsync(Ct);
            await using var scope = api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Visits.ExecuteUpdateAsync(
                set => set.SetProperty(v => v.VisitedAt, v => v.VisitedAt.AddDays(-1)), Ct);
            return text;
        },
        ["the popular comments"] = () => TextAsync("/api/v1/comments/popular", null),
        ["the blog's comments"] = () => TextAsync($"/api/v1/comments/blogs/{_blog}", null),
        // The row of a bookmark stays without the comment (ADR-0116).
        ["the bookmarks"] = async () => JsonDocument.Parse(await TextAsync("/api/v1/comments/bookmarks", _other))
            .RootElement.GetProperty("items")[0].GetProperty("comment").GetRawText(),
        ["the best comment of the feed"] = () => TextAsync("/api/v1/feeds/fresh?limit=20", null),
    };

    private static string PathOf(Guid comment, string kind) => $"/api/v1/moderation/comments/{comment}/sanctions/{kind}";

    private static Guid IdOf(JsonElement comment) => comment.GetProperty("id").GetGuid();

    private Task<HttpResponseMessage> PutAsync(Guid comment, string kind, Guid? by, string reason, string? note = null) =>
        SendAsync(HttpMethod.Post, PathOf(comment, kind), by, JsonSerializer.Serialize(new { reason, note }));

    private Task<HttpResponseMessage> EraseAsync(Guid comment, Guid? by, string note) =>
        SendAsync(
            HttpMethod.Post, $"/api/v1/moderation/comments/{comment}/guest-erasure", by, JsonSerializer.Serialize(new { note }));

    private async Task LiftAsync(Guid comment, string kind, Guid by, HttpStatusCode expected)
    {
        using var lift = await SendAsync(HttpMethod.Delete, PathOf(comment, kind), by);
        Assert.Equal(expected, lift.StatusCode);
    }

    private async Task<JsonElement> AccessAsync(Guid post, Guid by)
    {
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/posts/{post}/comment-sanctions", by);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        return await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<List<JsonElement>> SanctionsAsync(Guid post, Guid by) =>
        [.. (await AccessAsync(post, by)).GetProperty("sanctions").EnumerateArray()];

    private Task<List<JsonElement>> JournalAsync(string filter) =>
        ListAsync($"/api/v1/moderation/journal?{filter}", _admin);

    private async Task<List<JsonElement>> ListAsync(string path, Guid by)
    {
        using var read = await SendAsync(HttpMethod.Get, path, by);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        return [.. (await read.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<List<JsonElement>> TreeAsync(Guid post) =>
        [.. (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{post}/comments", Ct))
            .GetProperty("comments").EnumerateArray()];

    private async Task<string> TextAsync(string path, Guid? by)
    {
        using var read = await SendAsync(HttpMethod.Get, path, by);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        return await read.Content.ReadAsStringAsync(Ct);
    }

    private async Task VisitAsync(Guid post) =>
        await OkAsync(HttpMethod.Post, $"/api/v1/posts/{post}/comments/visit", _other);

    private async Task OkAsync(HttpMethod method, string path, Guid by, string? content = null)
    {
        using var response = await SendAsync(method, path, by, content);
        Assert.True(response.IsSuccessStatusCode, $"{path}: {response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private Task<HttpResponseMessage> TryCommentAsync(
        Guid post, string text, Guid? parentId, Guid by, object? attachments = null) =>
        SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{post}/comments", by, JsonSerializer.Serialize(new { text, parentId, attachments }));

    private async Task<Guid> CommentAsync(Guid post, string text, Guid? parentId, Guid by, object? attachments = null)
    {
        api.Time.Advance(TimeSpan.FromSeconds(1));
        using var created = await TryCommentAsync(post, text, parentId, by, attachments);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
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

    private async Task<Guid> PublishedAsync(Guid? blog)
    {
        var blogId = blog is { } b ? $"\"{b}\"" : "null";
        var input = $$"""{"blogId": {{blogId}}, "title": "Пост", "body": {{PostFactory.Body("Текст.")}}}""";
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await OkAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);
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

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
