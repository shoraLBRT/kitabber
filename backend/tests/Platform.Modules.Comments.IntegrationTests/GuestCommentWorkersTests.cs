using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Telegram.Contracts;
using Platform.Testing.Api;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E19-13 (FR-TG-6, ADR-0245): the real workers host (in-memory bus) carries the comments of a linked channel's discussion
/// group over under the platform post of the channel's post. A comment appears within a minute, replies keep their tree,
/// an edit changes the text, a post that comes after its thread still gets its comments; a channel whose author has not
/// turned the comments on gives none, and the antispam rejects as for any comment. E19-15 (ADR-0255): the comments read
/// from the group's history for an import come with their own dates and tree, page after page, without doubles, and
/// bring back those the live path dropped. The test plays the gateway.
/// </summary>
public sealed class GuestCommentWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const long _channelId = -1001000000300;
    private const long _groupId = -1001000000301;
    private static readonly string _channel = _channelId.ToString(CultureInfo.InvariantCulture);
    private static readonly string _group = _groupId.ToString(CultureInfo.InvariantCulture);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);
    private static readonly TelegramChat _chat = new(_groupId, TelegramChatKind.Group, "Записки садовника: чат", "sadovnik_chat");

    private readonly Guid _author = Guid.CreateVersion7();
    private readonly RecordingGateway _gateway = new();
    private IHost _host = null!;
    private Guid _blog;
    private long _update;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]);
        builder.Services.AddSingleton<ITelegramGateway>(_gateway);
        _host = builder.Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Database.MigrateAsync(Ct);
                var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
                var blog = Subsite.CreatePersonal(_author, DateTimeOffset.UtcNow);
                blogs.Subsites.Add(blog);
                var channel = BlogChannel.Link(blog.Id, _channel, new Uri("https://t.me/sadovnik"), DateTimeOffset.UtcNow);
                channel.ChangeGuestComments(true);
                blogs.Channels.Add(channel);
                await blogs.SaveChangesAsync(Ct);
                _blog = blog.Id;
            }

            await _host.StartAsync(Ct);
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }

    [Fact]
    public async Task ACommentAppearsUnderThePostWithinAMinuteAndRepliesKeepTheirTree()
    {
        var post = await PostAsync(40);
        var watch = Stopwatch.StartNew();

        await ConsumedAsync(await DeliverAsync(Copy(100, 40)));
        await ConsumedAsync(await DeliverAsync(Comment(101, "Поливаю утром — так лучше?", replyTo: 100) with
        {
            Sender = new TelegramSender(TelegramSenderKind.Person, 7, "Иван", "ivan_sad"),
        }));
        await ConsumedAsync(await DeliverAsync(Comment(102, "Утром тоже можно.", replyTo: 101)));
        await ConsumedAsync(await DeliverAsync(Comment(103, "Согласен.", replyTo: 102)));
        watch.Stop();

        var comments = (await CommentsAsync()).ToDictionary(c => c.SourceMessage!);
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1), $"carried in {watch.Elapsed}");
        Assert.Equal(["101", "102", "103"], comments.Keys.Order());
        Assert.All(comments.Values, c => Assert.Equal((post, CommentKind.Guest, (DateTimeOffset?)null), (c.PostId, c.Kind, c.HeldAt)));
        var first = comments["101"];
        Assert.Equal((1, (Guid?)null), (first.Depth, first.ParentId));
        Assert.Equal(("Иван", "https://t.me/ivan_sad"), (first.GuestName, first.GuestUrl));
        Assert.Equal((_group, "https://t.me/sadovnik_chat/101"), (first.SourceChannel, first.SourceUrl));
        Assert.Equal("Поливаю утром — так лучше?", first.Text);
        Assert.Equal((2, (Guid?)first.Id), (comments["102"].Depth, comments["102"].ParentId));
        Assert.Equal((3, (Guid?)comments["102"].Id), (comments["103"].Depth, comments["103"].ParentId));
        // The comment opens the thread once: the copy delivered again is not a second thread.
        await ConsumedAsync(await DeliverAsync(Copy(100, 40)));
        Assert.Single(await ThreadsAsync());
    }

    [Fact]
    public async Task AReplyThatOvertakesItsParentAndThreadStillKeepsItsPlace()
    {
        var post = await PostAsync(44);

        // The bus does not keep the gateway's order (ADR-0236): the reply comes first, then its parent, then the copy.
        var reply = await DeliverAsync(Comment(502, "Ответ, который обогнал", replyTo: 501));
        var parent = await DeliverAsync(Comment(501, "Вопрос", replyTo: 500));
        await DeliverAsync(Copy(500, 44));
        await ConsumedAsync(reply);
        await ConsumedAsync(parent);

        var comments = (await CommentsAsync()).ToDictionary(c => c.SourceMessage!);
        Assert.Equal((post, 1), (comments["501"].PostId, comments["501"].Depth));
        Assert.Equal((2, (Guid?)comments["501"].Id), (comments["502"].Depth, comments["502"].ParentId));
    }

    [Fact]
    public async Task AnEditInTelegramChangesTheTextAndAnOlderVersionDoesNot()
    {
        await PostAsync(41);
        var sentAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds());
        await ConsumedAsync(await DeliverAsync(Copy(200, 41)));
        var original = Comment(201, "Первая версия", replyTo: 200) with { SentAt = sentAt };
        await ConsumedAsync(await DeliverAsync(original));
        await ConsumedAsync(await DeliverAsync(original with { Text = "Вторая версия", EditedAt = sentAt.AddMinutes(2) }));
        await ConsumedAsync(await DeliverAsync(original with { Text = "Устаревшая версия", EditedAt = sentAt.AddMinutes(1) }));
        await ConsumedAsync(await DeliverAsync(original));

        var comment = Assert.Single(await CommentsAsync());
        Assert.Equal(("Вторая версия", (DateTimeOffset?)sentAt.AddMinutes(2)), (comment.Text, comment.EditedAt));
        Assert.Equal(sentAt, comment.SourcePublishedAt);
    }

    [Fact]
    public async Task ACommentTheAntispamHoldsWaitsForAModerator()
    {
        await PostAsync(45);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AntispamLists>()
                .AddAsync(SpamLists.StopWord, "казино", Guid.CreateVersion7(), Ct);
        }

        await ConsumedAsync(await DeliverAsync(Copy(600, 45)));
        await ConsumedAsync(await DeliverAsync(Comment(601, "Заходите в казино", replyTo: 600)));

        // E19-17 (#232): it is kept hidden from every read and waits in the review queue, without an author.
        var comment = Assert.Single(await CommentsAsync());
        Assert.NotNull(comment.HeldAt);
        await using var read = _host.Services.CreateAsyncScope();
        var item = Assert.Single(await read.ServiceProvider.GetRequiredService<ModerationDbContext>().ReviewItems.AsNoTracking()
            .ToListAsync(Ct));
        Assert.Equal((comment.Id, SpamCheckRequest.GuestAuthor, true), (item.ContentId, item.AuthorAccountId, item.Held));
    }

    [Fact]
    public async Task ACommentThePostAuthorDeletedComesBackNeitherWithAnEditNorWithAReply()
    {
        await PostAsync(46);
        var sentAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds());
        await ConsumedAsync(await DeliverAsync(Copy(700, 46)));
        var original = Comment(701, "Неуместный комментарий", replyTo: 700) with { SentAt = sentAt };
        await ConsumedAsync(await DeliverAsync(original));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            // As the post's author's deletion of the thread leaves it (#232): a deleted mark.
            var db = scope.ServiceProvider.GetRequiredService<CommentsDbContext>();
            (await db.Comments.SingleAsync(Ct)).Delete(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(Ct);
        }

        await ConsumedAsync(await DeliverAsync(original with { Text = "Исправленный", EditedAt = sentAt.AddMinutes(2) }));
        await ConsumedAsync(await DeliverAsync(original));
        await ConsumedAsync(await DeliverAsync(Comment(702, "Ответ на скрытый", replyTo: 701)));

        var mark = Assert.Single(await CommentsAsync());
        Assert.Equal(("701", true, string.Empty), (mark.SourceMessage, mark.IsDeleted, mark.Text));
    }

    [Fact]
    public async Task ACommentErasedOnRequestComesBackNeitherLiveNorWithTheHistory()
    {
        // E19-18 (ADR-0256): the moderator erased it on its author's request; the bridge must not carry it over again.
        await PostAsync(49);
        var original = Comment(1001, "Удалите меня", replyTo: 1000);
        await ConsumedAsync(await DeliverAsync(Copy(1000, 49)));
        await ConsumedAsync(await DeliverAsync(original));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CommentsDbContext>();
            Assert.True((await db.Comments.SingleAsync(Ct)).EraseGuest(DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        await ConsumedAsync(await DeliverAsync(original with { Text = "Правка", EditedAt = DateTimeOffset.UtcNow.AddMinutes(1) }));
        await ConsumedAsync(await DeliverAsync(original));
        await ConsumedAsync(await DeliverAsync(
            new TelegramCommentsRead(Guid.CreateVersion7(), _channelId, 49, Copy(1000, 49), [original], null)));

        var mark = Assert.Single(await CommentsAsync());
        Assert.Equal(
            ("1001", true, string.Empty, (string?)string.Empty, (string?)null),
            (mark.SourceMessage, mark.IsDeleted, mark.Text, mark.GuestName, mark.GuestUrl));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnlinkingTheChannelErasesItsGuestCommentsAndHidesItsPostsWhenTheAuthorChoseTo(bool hidePosts)
    {
        // E19-18 (FR-TG-1, ADR-0256): the guest comments go whatever the author chose; the posts only when asked.
        var post = await PostAsync(50);
        var native = await NativePostAsync();
        await ConsumedAsync(await DeliverAsync(Copy(1100, 50)));
        await ConsumedAsync(await DeliverAsync(Comment(1101, "Хороший пост", replyTo: 1100)));
        await ConsumedAsync(await DeliverAsync(Comment(1102, "Согласен", replyTo: 1101)));

        var id = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(
            new ChannelUnlinked(_blog, _author, _channel, hidePosts, DateTimeOffset.UtcNow),
            context => context.MessageId = id,
            Ct);
        await ConsumedAsync(id);
        await ConsumedAsync<PostsDbContext>(id);

        Assert.All(await CommentsAsync(), c => Assert.True(c.IsErasedGuest));
        Assert.Equal(2, (await CommentsAsync()).Count);
        await using var scope = _host.Services.CreateAsyncScope();
        var posts = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.AsNoTracking()
            .ToDictionaryAsync(p => p.Id, p => p.Status, Ct);
        Assert.Equal(hidePosts ? PostStatus.Draft : PostStatus.Published, posts[post]);
        Assert.Equal(PostStatus.Published, posts[native]);
    }

    [Fact]
    public async Task APostThatComesAfterItsThreadStillGetsItsComments()
    {
        // The copy reaches the group at once; the post comes when its files are copied (ADR-0242).
        await ConsumedAsync(await DeliverAsync(Copy(300, 42)));
        await ConsumedAsync(await DeliverAsync(Comment(301, "Раньше поста", replyTo: 300)));
        var waiting = Assert.Single(await ThreadsAsync());
        Assert.Null(waiting.PostId);
        Assert.Empty(await CommentsAsync());

        var post = await PostAsync(42);
        await ConsumedAsync(await DeliverAsync(Comment(302, "После поста", replyTo: 300)));

        Assert.Equal(post, Assert.Single(await ThreadsAsync()).PostId);
        Assert.Equal("302", Assert.Single(await CommentsAsync()).SourceMessage);
    }

    [Fact]
    public async Task NothingIsTakenUntilTheAuthorTurnsTheCommentsOnAndTheAntispamStillDecides()
    {
        await PostAsync(43);
        await TakeCommentsAsync(false);
        await ConsumedAsync(await DeliverAsync(Copy(400, 43)));
        await ConsumedAsync(await DeliverAsync(Comment(401, "Без согласия автора", replyTo: 400)));
        // The thread holds numbers only; no one's text is kept.
        Assert.Single(await ThreadsAsync());
        Assert.Empty(await CommentsAsync());

        await TakeCommentsAsync(true);
        await ConsumedAsync(await DeliverAsync(Comment(402, "Бл@ть", replyTo: 400)));
        // A message outside any thread of a post — the group's own talk — is not a comment.
        await ConsumedAsync(await DeliverAsync(Comment(403, "Просто разговор", replyTo: null) with { ThreadId = null }));
        await ConsumedAsync(await DeliverAsync(Comment(404, "Хороший пост", replyTo: 400)));

        Assert.Equal("404", Assert.Single(await CommentsAsync()).SourceMessage);
    }

    [Fact]
    public async Task PastCommentsComeWithTheirDatesAndTreePageByPageWithoutDoubles()
    {
        var post = await PostAsync(47);
        var request = Guid.CreateVersion7();
        var old = DateTimeOffset.FromUnixTimeSeconds(1735700000);
        var question = Comment(801, "Когда сажать чеснок?", replyTo: 800) with { SentAt = old };
        var answer = Comment(802, "Под зиму.", replyTo: 801) with { SentAt = old.AddHours(1) };
        var first = new TelegramCommentsRead(request, _channelId, 47, Copy(800, 47), [answer, question], NextAfterMessageId: 802);

        await ConsumedAsync(await DeliverAsync(first));

        // The page is carried oldest first, so the answer finds its question; the next page is asked for.
        var comments = (await CommentsAsync()).ToDictionary(c => c.SourceMessage!);
        Assert.Equal(["801", "802"], comments.Keys.Order());
        Assert.Equal((post, old, old), (comments["801"].PostId, comments["801"].CreatedAt, comments["801"].SourcePublishedAt));
        Assert.Equal((old.AddHours(1), (Guid?)comments["801"].Id), (comments["802"].CreatedAt, comments["802"].ParentId));
        var next = Assert.Single(_gateway.CommentRequests);
        Assert.Equal((request, _channelId, 47, (int?)802), (next.RequestId, next.ChannelId, next.MessageId, next.AfterMessageId));

        // The last page: a reply to a comment of the first page keeps its place; nothing more is asked.
        var late = Comment(803, "А весной?", replyTo: 801) with { SentAt = old.AddDays(1) };
        await ConsumedAsync(await DeliverAsync(new TelegramCommentsRead(request, _channelId, 47, Copy(800, 47), [late], null)));
        Assert.Equal(comments["801"].Id, (await CommentsAsync()).Single(c => c.SourceMessage == "803").ParentId);
        Assert.Single(_gateway.CommentRequests);

        // Read again by a second import, the comments are not doubled.
        await ConsumedAsync(await DeliverAsync(first with { RequestId = Guid.CreateVersion7(), NextAfterMessageId = null }));
        Assert.Equal(3, (await CommentsAsync()).Count);
        Assert.Single(await ThreadsAsync());
    }

    [Fact]
    public async Task TheHistoryBringsBackACommentTheLivePathDroppedButNotWhileTheCommentsAreOff()
    {
        // A comment that came before its post (ADR-0245) was dropped.
        await ConsumedAsync(await DeliverAsync(Copy(900, 48)));
        await ConsumedAsync(await DeliverAsync(Comment(901, "Раньше поста", replyTo: 900)));
        var post = await PostAsync(48);
        Assert.Empty(await CommentsAsync());
        var page = new TelegramCommentsRead(
            Guid.CreateVersion7(), _channelId, 48, Copy(900, 48), [Comment(901, "Раньше поста", replyTo: 900)], null);

        // While the author keeps the comments off, the history brings nothing either.
        await TakeCommentsAsync(false);
        await ConsumedAsync(await DeliverAsync(page));
        Assert.Empty(await CommentsAsync());

        await TakeCommentsAsync(true);
        await ConsumedAsync(await DeliverAsync(page with { RequestId = Guid.CreateVersion7() }));
        var carried = Assert.Single(await CommentsAsync());
        Assert.Equal((post, "901"), (carried.PostId, carried.SourceMessage));
    }

    private static TelegramMessageReceived Copy(int id, int channelPost) => Message(id) with
    {
        Sender = new TelegramSender(TelegramSenderKind.Chat, _channelId, "Записки садовника", "sadovnik"),
        Forward = new TelegramForward(_channelId, channelPost, Automatic: true),
        Text = "Пост канала",
    };

    private static TelegramMessageReceived Comment(int id, string text, int? replyTo) => Message(id) with
    {
        Sender = new TelegramSender(TelegramSenderKind.Person, 1000 + id, "Гость " + id, null),
        ThreadId = replyTo is null ? null : ThreadOf(replyTo.Value),
        ReplyToMessageId = replyTo,
        Text = text,
    };

    // The thread of every comment of a test is the copy, whose number ends in 00.
    private static int ThreadOf(int message) => message / 100 * 100;

    private static TelegramMessageReceived Message(int id) => new()
    {
        UpdateId = 0,
        ReceivedAt = DateTimeOffset.UtcNow,
        Chat = _chat,
        MessageId = id,
        SentAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
    };

    private async Task<Guid> PostAsync(int channelPost)
    {
        var now = DateTimeOffset.UtcNow;
        var message = channelPost.ToString(CultureInfo.InvariantCulture);
        var post = Post.CreateImported(
            _author, _blog, "Полив", PostFactory.Body("Поливаем вечером."),
            new PostSource(_channel, message, new Uri("https://t.me/sadovnik/" + message), now), now);
        post.Publish(now);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        db.Posts.Add(post);
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private async Task<Guid> NativePostAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var post = Post.CreateDraft(_author, _blog, "Свой пост", PostFactory.Body("Написан на платформе."), now);
        post.Publish(now);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        db.Posts.Add(post);
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private async Task TakeCommentsAsync(bool taken)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        var channel = await blogs.Channels.SingleAsync(c => c.Channel == _channel, Ct);
        channel.ChangeGuestComments(taken);
        await blogs.SaveChangesAsync(Ct);
    }

    private async Task<Guid> DeliverAsync(TelegramMessageReceived message)
    {
        var id = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(
            message with { UpdateId = Interlocked.Increment(ref _update) }, context => context.MessageId = id, Ct);
        return id;
    }

    private async Task<Guid> DeliverAsync(TelegramCommentsRead page)
    {
        var id = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(page, context => context.MessageId = id, Ct);
        return id;
    }

    // Waits until the Comments module has handled the message (its inbox, ADR-0005).
    private Task ConsumedAsync(Guid messageId) => ConsumedAsync<CommentsDbContext>(messageId);

    // Waits until the module of the database has handled the message (its inbox, ADR-0005).
    private async Task ConsumedAsync<TContext>(Guid messageId)
        where TContext : DbContext
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<TContext>().Set<InboxState>()
                    .AnyAsync(i => i.MessageId == messageId && i.Consumed != null, Ct))
                {
                    return;
                }
            }

            await Task.Delay(100, deadline.Token);
        }
    }

    private async Task<List<Comment>> CommentsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments.IgnoreQueryFilters().AsNoTracking()
            .OrderBy(c => c.Path).ToListAsync(Ct);
    }

    private async Task<List<GuestThread>> ThreadsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().GuestThreads.AsNoTracking().ToListAsync(Ct);
    }

    // The gateway of the test: the comment requests are noted; the test answers them itself.
    private sealed class RecordingGateway : ITelegramGateway
    {
        public ConcurrentQueue<ReadTelegramComments> CommentRequests { get; } = new();

        public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) => Task.CompletedTask;

        public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default) => Task.CompletedTask;

        public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default)
        {
            CommentRequests.Enqueue(command);
            return Task.CompletedTask;
        }
    }
}
