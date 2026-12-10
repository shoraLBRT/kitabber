using System.Collections.Concurrent;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Notifications.Contracts;
using Platform.Modules.Notifications.Threads;
using Platform.Modules.Reactions.Contracts;
using Platform.Realtime;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Testing.Realtime;
using Platform.Workers;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>A black list for the tests: the pairs «recipient, actor» it holds are suppressed.</summary>
public sealed class FakeSuppression : INotificationSuppression
{
    private readonly ConcurrentDictionary<(Guid Recipient, Guid Actor), bool> _blocked = new();

    public void Block(Guid recipient, Guid actor) => _blocked[(recipient, actor)] = true;

    public Task<IReadOnlySet<Guid>> SuppressedActorsAsync(
        Guid recipientAccountId,
        IReadOnlyCollection<Guid> actorAccountIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(
            actorAccountIds.Where(a => _blocked.ContainsKey((recipientAccountId, a))).ToHashSet());
}

/// <summary>
/// E12-01 (FR-NOTIFY, ADR-0092): the real workers host (<see cref="WorkerHost.CreateBuilder"/>, in-memory bus) turns
/// the events of Comments, Reactions and Blogs into notifications. A reply, a comment on a post, a mention, a reaction
/// and a subscription each notify the person they concern; a person the recipient blocked notifies no one; a repeated
/// event — the same message or a new one of the same action — adds nothing; a deleted account loses its notifications.
/// </summary>
public sealed class NotificationGenerationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset _at = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeSuppression _suppression = new();
    private readonly RecordingPublisher _realtime = new();
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory", "--Media:Storage:Provider", "InMemory",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]);
        builder.Services.AddSingleton<INotificationSuppression>(_suppression);
        builder.Services.AddSingleton<IRealtimePublisher>(_realtime);
        _host = builder.Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<Preferences.PreferencesDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<Blogs.BlogsDbContext>().Database.MigrateAsync(Ct);
            }

            await _host.StartAsync(Ct);
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }

    // E11-04, ADR-0118: a new post notifies the subscribers of its topic and of its author's blog who turned the bell
    // on, once each, even when the event comes again; not a subscriber without the bell, not someone who blocked the
    // author.
    [Fact]
    public async Task ANewPostNotifiesTheSubscribersWithTheBell()
    {
        var author = NewAccount();
        var inTopic = NewAccount();
        var inBlog = NewAccount();
        var silent = NewAccount();
        var blocking = NewAccount();
        var personal = Blogs.Subsite.CreatePersonal(author, _at);
        var topic = Blogs.Subsite.CreateTopic("Наука", "bellnews", NewAccount(), _at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var blogs = scope.ServiceProvider.GetRequiredService<Blogs.BlogsDbContext>();
            blogs.Subsites.AddRange(personal, topic);
            blogs.Subscriptions.AddRange(
                Bell(inTopic, topic.Id, on: true),
                Bell(inBlog, personal.Id, on: true),
                Bell(blocking, topic.Id, on: true),
                Bell(silent, topic.Id, on: false));
            await blogs.SaveChangesAsync(Ct);
        }

        _suppression.Block(blocking, author);
        var post = Guid.CreateVersion7(_at);
        var published = new Posts.Contracts.PostPublished(post, topic.Id, author, _at);
        await PublishAsync(published);
        await PublishAsync(published);

        foreach (var reader in new[] { inTopic, inBlog })
        {
            var notification = Assert.Single(await NotificationsOfAsync(reader));
            Assert.Equal((NotificationType.SubscriptionPost, author, post, topic.Id),
                (notification.Type, notification.ActorAccountId, notification.PostId, notification.BlogId));
        }

        Assert.Empty(await NotificationsOfAsync(silent));
        Assert.Empty(await NotificationsOfAsync(blocking));
        Assert.Empty(await NotificationsOfAsync(author));
    }

    // E05-21, ADR-0148: a post's mentions notify the owners of the personal blogs, once each even when the event comes
    // again; not the author, not a topic, and not when either of the two blocked the other.
    [Fact]
    public async Task MentionInAPostNotifiesTheOwnersOfTheMentionedBlogs()
    {
        var author = NewAccount();
        var mentioned = NewAccount();
        var blockedAuthor = NewAccount();
        var blockedByAuthor = NewAccount();
        var blogs = new[] { mentioned, blockedAuthor, blockedByAuthor, author }
            .Select(owner => Blogs.Subsite.CreatePersonal(owner, _at)).ToList();
        var topic = Blogs.Subsite.CreateTopic("Кино", "mentioncinema", NewAccount(), _at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Blogs.BlogsDbContext>();
            db.Subsites.AddRange([.. blogs, topic]);
            await db.SaveChangesAsync(Ct);
        }

        _suppression.Block(blockedAuthor, author);
        _suppression.Block(author, blockedByAuthor);
        var post = Guid.CreateVersion7(_at);
        var mention = new Posts.Contracts.PostMentioned(
            post, author, [.. blogs.Select(b => b.Id), topic.Id, Guid.NewGuid()], _at);
        await PublishAsync(mention);
        await PublishAsync(mention with { MentionedBlogIds = [blogs[0].Id] });

        var notification = Assert.Single(await NotificationsOfAsync(mentioned));
        Assert.Equal((NotificationType.PostMention, author, post, blogs[0].Id),
            (notification.Type, notification.ActorAccountId, notification.PostId, notification.BlogId));
        Assert.Empty(await NotificationsOfAsync(blockedAuthor));
        Assert.Empty(await NotificationsOfAsync(blockedByAuthor));
        Assert.Empty(await NotificationsOfAsync(author));
        Assert.Empty(await NotificationsOfAsync(topic.OwnerAccountId!.Value));
    }

    // E07-10, ADR-0163: a reply post notifies the original's author once, even when the event comes again; not when
    // either of the two blocked the other.
    [Fact]
    public async Task ReplyPostNotifiesTheOriginalsAuthorUnlessEitherBlockedTheOther()
    {
        var author = NewAccount();
        var replier = NewAccount();
        var blocking = NewAccount();
        var blockedByReplier = NewAccount();
        _suppression.Block(blocking, replier);
        _suppression.Block(replier, blockedByReplier);
        var reply = Guid.CreateVersion7(_at);
        var replied = new Posts.Contracts.PostReplied(reply, Guid.CreateVersion7(_at), author, replier, _at);

        await PublishAsync(replied);
        await PublishAsync(replied);
        await PublishAsync(replied with { ReplyId = Guid.CreateVersion7(_at), PostAuthorAccountId = blocking });
        await PublishAsync(replied with { ReplyId = Guid.CreateVersion7(_at), PostAuthorAccountId = blockedByReplier });

        var notification = Assert.Single(await NotificationsOfAsync(author));
        Assert.Equal((NotificationType.PostReply, replier, reply),
            (notification.Type, notification.ActorAccountId, notification.PostId));
        Assert.Empty(await NotificationsOfAsync(blocking));
        Assert.Empty(await NotificationsOfAsync(blockedByReplier));
        Assert.Empty(await NotificationsOfAsync(replier));
    }

    // E15-04, ADR-0169: the author is told of a sanction with its reason, once per sanction, and of its lift.
    [Fact]
    public async Task SanctionAndItsLiftNotifyTheAuthorWithTheReason()
    {
        var author = NewAccount();
        var post = Guid.CreateVersion7(_at);
        var sanction = Guid.CreateVersion7(_at);
        var sanctioned = new Moderation.Contracts.PostSanctioned(
            sanction, post, author, "feed_exclusion", "Спам и обман", "Ссылки на казино", _at, "4");

        await PublishAsync(sanctioned);
        await PublishAsync(sanctioned);
        await PublishAsync(new Moderation.Contracts.PostSanctionLifted(sanction, post, author, "feed_exclusion", _at));

        var notifications = await NotificationsOfAsync(author);
        Assert.Equal(2, notifications.Count);
        var put = Assert.Single(notifications, n => n.Type == NotificationType.ModerationSanction);
        Assert.Equal((Guid.Empty, post, "feed_exclusion", "Спам и обман", "Ссылки на казино", "4"),
            (put.ActorAccountId, put.PostId, put.Sanction, put.Reason, put.ReasonNote, put.Rule));
        Assert.Contains(notifications, n => n.Type == NotificationType.ModerationSanctionLifted);
    }

    // E15-16, ADR-0190.
    [Fact]
    public async Task ContentTakenOffInTheQueueNotifiesItsAuthorOnceWithTheRule()
    {
        var author = NewAccount();
        var post = Guid.CreateVersion7(_at);
        var comment = Guid.CreateVersion7(_at);
        var rejected = new Moderation.Contracts.ContentRejected(
            Guid.CreateVersion7(_at), author, "comment", post, comment, "Спам и обман", "4", _at);

        await PublishAsync(rejected);
        await PublishAsync(rejected);

        var notification = Assert.Single(await NotificationsOfAsync(author));
        Assert.Equal((NotificationType.ModerationContentRejected, Guid.Empty, (Guid?)post, (Guid?)comment),
            (notification.Type, notification.ActorAccountId, notification.PostId, notification.CommentId));
        Assert.Equal(("comment", "Спам и обман", "4"), (notification.Sanction, notification.Reason, notification.Rule));
    }

    private static Blogs.Subscriptions.Subscription Bell(Guid account, Guid blog, bool on)
    {
        var subscription = Blogs.Subscriptions.Subscription.Create(account, blog, _at);
        subscription.SetNewPostNotifications(on);
        return subscription;
    }

    [Fact]
    public async Task ReplyReactionMentionAndSubscriptionNotify()
    {
        var postAuthor = NewAccount();
        var parentAuthor = NewAccount();
        var mentioned = NewAccount();
        var actor = NewAccount();
        var post = Guid.CreateVersion7(_at);
        var comment = Guid.CreateVersion7(_at);
        var blog = Guid.CreateVersion7(_at);

        await PublishAsync(new CommentPosted(comment, post, postAuthor, actor, Guid.CreateVersion7(_at), parentAuthor,
            [mentioned], _at));
        await PublishAsync(new ReactionPut("post", post, post, postAuthor, actor, "like", _at.AddMinutes(1)));
        await PublishAsync(new BlogSubscribed(blog, BlogKind.Personal, postAuthor, actor, _at.AddMinutes(2)));

        Assert.Equal(
            [NotificationType.PostComment, NotificationType.Reaction, NotificationType.NewSubscriber],
            (await NotificationsOfAsync(postAuthor)).Select(n => n.Type));
        var reply = Assert.Single(await NotificationsOfAsync(parentAuthor));
        Assert.Equal((NotificationType.CommentReply, actor, post, comment), (reply.Type, reply.ActorAccountId, reply.PostId,
            reply.CommentId));
        Assert.Null(reply.ReadAt);
        Assert.Equal(_at, reply.CreatedAt);
        var mention = Assert.Single(await NotificationsOfAsync(mentioned));
        Assert.Equal(NotificationType.Mention, mention.Type);
        Assert.Empty(await NotificationsOfAsync(actor));
    }

    // E09-11, ADR-0165: an edit's new mentions notify, but not the person the comment already notified as the addressee.
    [Fact]
    public async Task EditOfACommentNotifiesItsNewMentionsOnce()
    {
        var postAuthor = NewAccount();
        var parentAuthor = NewAccount();
        var mentioned = NewAccount();
        var actor = NewAccount();
        var post = Guid.CreateVersion7(_at);
        var comment = Guid.CreateVersion7(_at);

        await PublishAsync(new CommentPosted(comment, post, postAuthor, actor, Guid.CreateVersion7(_at), parentAuthor,
            [], _at));
        await PublishAsync(new CommentMentionsAdded(comment, post, actor, [mentioned, parentAuthor], _at.AddMinutes(1)));

        var mention = Assert.Single(await NotificationsOfAsync(mentioned));
        Assert.Equal((NotificationType.Mention, actor, post, comment), (mention.Type, mention.ActorAccountId,
            mention.PostId, mention.CommentId));
        Assert.Equal(NotificationType.CommentReply, Assert.Single(await NotificationsOfAsync(parentAuthor)).Type);
    }

    // E10-08, ADR-0117: a repost notifies the original's author, about the original.
    [Fact]
    public async Task RepostNotifiesTheOriginalsAuthor()
    {
        var author = NewAccount();
        var reposter = NewAccount();
        var post = Guid.CreateVersion7(_at);

        await PublishAsync(new Posts.Contracts.PostReposted(Guid.CreateVersion7(_at), post, author, reposter, _at));

        var repost = Assert.Single(await NotificationsOfAsync(author));
        Assert.Equal((NotificationType.Repost, reposter, post), (repost.Type, repost.ActorAccountId, repost.PostId));
        Assert.Empty(await NotificationsOfAsync(reposter));
    }

    // E07-13, ADR-0232: an invitation to be a co-author notifies the invited person about the post, once.
    [Fact]
    public async Task AnInvitationOfACoAuthorNotifiesThePersonOnce()
    {
        var author = NewAccount();
        var invited = NewAccount();
        var post = Guid.CreateVersion7(_at);

        await PublishAsync(new Posts.Contracts.CoAuthorInvited(post, author, invited, _at));
        await PublishAsync(new Posts.Contracts.CoAuthorInvited(post, author, invited, _at.AddHours(1)));

        var row = Assert.Single(await NotificationsOfAsync(invited));
        Assert.Equal((NotificationType.CoAuthorInvitation, author, post), (row.Type, row.ActorAccountId, row.PostId));
        Assert.Empty(await NotificationsOfAsync(author));
    }

    // E19-10, ADR-0243: a proposal of a channel's post notifies its author once, and its answer takes the notification
    // away; another proposal stays.
    [Fact]
    public async Task AProposalOfAChannelPostNotifiesItsAuthorUntilAnswered()
    {
        var author = NewAccount();
        var blog = Guid.CreateVersion7(_at);
        var post = Guid.CreateVersion7(_at);
        var other = Guid.CreateVersion7(_at.AddMinutes(1));
        var url = new Uri("https://t.me/channel/7");
        var proposed = new Posts.Contracts.TelegramPostProposed(post, blog, author, "-1001", url, _at);

        await PublishAsync(proposed);
        await PublishAsync(proposed);
        await PublishAsync(proposed with { PostId = other, OccurredAt = _at.AddMinutes(1) });

        var rows = await NotificationsOfAsync(author);
        Assert.Equal(2, rows.Count);
        var row = rows.Single(n => n.PostId == post);
        Assert.Equal((NotificationType.TelegramPostProposal, author, blog), (row.Type, row.ActorAccountId, row.BlogId));

        await PublishAsync(new Posts.Contracts.TelegramPostProposalSettled(post, author, false, _at.AddHours(1)));

        Assert.Equal([other], (await NotificationsOfAsync(author)).Select(n => n.PostId));
    }

    // E19-11, ADR-0254: an edit of a channel's post offered to its author notifies them once per offer; the end of an
    // offer takes it and the earlier ones away, a later offer stays.
    [Fact]
    public async Task AnOfferedEditOfAChannelPostNotifiesItsAuthorUntilSettled()
    {
        var author = NewAccount();
        var blog = Guid.CreateVersion7(_at);
        var post = Guid.CreateVersion7(_at);
        var offered = new Posts.Contracts.TelegramPostEditOffered(post, blog, author, _at);

        await PublishAsync(offered);
        await PublishAsync(offered);
        await PublishAsync(offered with { OccurredAt = _at.AddMinutes(5) });

        var rows = await NotificationsOfAsync(author);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, n => Assert.Equal(
            (NotificationType.TelegramPostEdit, author, post, blog), (n.Type, n.ActorAccountId, n.PostId, n.BlogId)));

        await PublishAsync(new Posts.Contracts.TelegramPostEditSettled(post, author, _at));

        Assert.Single(await NotificationsOfAsync(author));
    }

    // E11-12, ADR-0121: an offer of a topic notifies the person it is offered to, about the topic.
    [Fact]
    public async Task AnOfferOfATopicNotifiesItsRecipient()
    {
        var owner = NewAccount();
        var recipient = NewAccount();
        var topic = Guid.CreateVersion7(_at);

        await PublishAsync(new TopicTransferOffered(topic, owner, recipient, _at));

        var offer = Assert.Single(await NotificationsOfAsync(recipient));
        Assert.Equal((NotificationType.TopicTransferOffer, owner, topic), (offer.Type, offer.ActorAccountId, offer.BlogId));
        Assert.Empty(await NotificationsOfAsync(owner));
    }

    [Fact]
    public async Task BlockedPersonNotifiesNoOne()
    {
        var author = NewAccount();
        var blocked = NewAccount();
        var other = NewAccount();
        var post = Guid.CreateVersion7(_at);
        _suppression.Block(author, blocked);

        await PublishAsync(new CommentPosted(Guid.CreateVersion7(_at), post, author, blocked, null, null, [], _at));
        await PublishAsync(new ReactionPut("post", post, post, author, blocked, "like", _at));
        await PublishAsync(new BlogSubscribed(Guid.CreateVersion7(_at), BlogKind.Personal, author, blocked, _at));
        Assert.Empty(await NotificationsOfAsync(author));

        // The black list is the recipient's: the same actions of someone else still notify.
        await PublishAsync(new ReactionPut("post", post, post, author, other, "like", _at));
        Assert.Single(await NotificationsOfAsync(author));
    }

    [Fact]
    public async Task AccountInTheRecipientsBlackListNotifiesNoOne()
    {
        var author = NewAccount();
        var blocked = NewAccount();
        var post = Guid.CreateVersion7(_at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Preferences.PreferencesDbContext>();
            db.BlockedAccounts.Add(new Preferences.Blocks.BlockedAccount
            {
                OwnerAccountId = author,
                AccountId = blocked,
                BlockedAt = _at,
            });
            await db.SaveChangesAsync(Ct);
        }

        await PublishAsync(new CommentPosted(Guid.CreateVersion7(_at), post, author, blocked, null, null, [], _at));
        await PublishAsync(new ReactionPut("post", post, post, author, blocked, "like", _at));

        Assert.Empty(await NotificationsOfAsync(author));
    }

    [Fact]
    public async Task RepeatedEventsAddNothing()
    {
        var author = NewAccount();
        var reader = NewAccount();
        var post = Guid.CreateVersion7(_at);
        var comment = new CommentPosted(Guid.CreateVersion7(_at), post, author, reader, null, null, [], _at);
        var like = new ReactionPut("post", post, post, author, reader, "like", _at.AddMinutes(1));
        var subscribed = new BlogSubscribed(Guid.CreateVersion7(_at), BlogKind.Personal, author, reader, _at.AddMinutes(2));

        var messageId = await PublishAsync(comment);
        // The same message again: the inbox drops it.
        await _host.Services.GetRequiredService<IBus>().Publish(comment, c => c.MessageId = messageId, Ct);
        // New messages of the same actions: a like taken back and put again, a subscription renewed.
        await PublishAsync(comment);
        await PublishAsync(like);
        await PublishAsync(like with { OccurredAt = _at.AddHours(1) });
        await PublishAsync(subscribed);
        await PublishAsync(subscribed with { OccurredAt = _at.AddHours(1) });

        Assert.Equal(
            [NotificationType.PostComment, NotificationType.Reaction, NotificationType.NewSubscriber],
            (await NotificationsOfAsync(author)).Select(n => n.Type));
    }

    [Fact]
    public async Task DeletedAccountLosesItsNotifications()
    {
        var deleted = NewAccount();
        var other = NewAccount();
        var post = Guid.CreateVersion7(_at);
        await PublishAsync(new ReactionPut("post", post, post, deleted, other, "like", _at));
        await PublishAsync(new ReactionPut("post", post, post, other, deleted, "like", _at));
        var otherPost = Guid.CreateVersion7(_at);
        var third = NewAccount();
        await PublishAsync(new ReactionPut("post", otherPost, otherPost, other, third, "like", _at));

        await PublishAsync(new AccountDeleted(deleted, _at.AddDays(1)));

        Assert.Empty(await NotificationsOfAsync(deleted));
        var kept = Assert.Single(await NotificationsOfAsync(other));
        Assert.Equal(third, kept.ActorAccountId);
    }

    // E12-08, ADR-0214: after «Отписаться от треда» the comments under the post notify of nothing — a reply, a comment on
    // the post, a mention, one added by an edit; a reaction, another post and another person are as before, and the
    // notifications come again once the mute is gone.
    [Fact]
    public async Task AMutedThreadNotifiesOfNoNewComment()
    {
        var reader = NewAccount();
        var other = NewAccount();
        var actor = NewAccount();
        var post = Guid.CreateVersion7(_at);
        var otherPost = Guid.CreateVersion7(_at);
        await MuteAsync(new MutedThread { AccountId = reader, PostId = post, MutedAt = _at });

        await PublishAsync(Posted(post, postAuthor: reader));
        await PublishAsync(Posted(post, postAuthor: other, parentAuthor: reader));
        await PublishAsync(Posted(post, postAuthor: other, mentioned: reader));
        await PublishAsync(new CommentMentionsAdded(Guid.CreateVersion7(_at), post, actor, [reader], _at));
        Assert.Empty(await NotificationsOfAsync(reader));
        Assert.Equal(2, (await NotificationsOfAsync(other)).Count);

        await PublishAsync(new ReactionPut("post", post, post, reader, actor, "like", _at));
        await PublishAsync(Posted(otherPost, postAuthor: reader));
        Assert.Equal(
            [(NotificationType.PostComment, otherPost), (NotificationType.Reaction, post)],
            (await NotificationsOfAsync(reader)).Select(n => (n.Type, n.PostId!.Value)).Order());

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().MutedThreads.ExecuteDeleteAsync(Ct);
        }

        await PublishAsync(Posted(post, postAuthor: reader));
        Assert.Contains(await NotificationsOfAsync(reader), n => n.Type == NotificationType.PostComment && n.PostId == post);

        CommentPosted Posted(Guid under, Guid postAuthor, Guid? parentAuthor = null, Guid? mentioned = null) =>
            new(Guid.CreateVersion7(_at), under, postAuthor, actor, parentAuthor is null ? null : Guid.CreateVersion7(_at),
                parentAuthor, mentioned is { } m ? [m] : [], _at);
    }

    [Fact]
    public async Task DeletedAccountLosesItsMutedThreads()
    {
        var deleted = NewAccount();
        var other = NewAccount();
        var post = Guid.CreateVersion7(_at);
        await MuteAsync(
            new MutedThread { AccountId = deleted, PostId = post, MutedAt = _at },
            new MutedThread { AccountId = other, PostId = post, MutedAt = _at });

        await PublishAsync(new AccountDeleted(deleted, _at.AddDays(1)));

        await using var scope = _host.Services.CreateAsyncScope();
        var left = await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().MutedThreads.ToListAsync(Ct);
        Assert.Equal(other, Assert.Single(left).AccountId);
    }

    // E12-04, ADR-0123: once the notifications of a comment are committed, each recipient's open pages hear
    // `notifications.changed` in their own account topic; the person who acted, who got nothing, hears nothing.
    [Fact]
    public async Task NewNotificationsTellTheRecipientsPages()
    {
        var postAuthor = NewAccount();
        var parentAuthor = NewAccount();
        var mentioned = NewAccount();
        var actor = NewAccount();
        var post = Guid.CreateVersion7(_at);

        await PublishAsync(new CommentPosted(Guid.CreateVersion7(_at), post, postAuthor, actor, Guid.CreateVersion7(_at),
            parentAuthor, [mentioned], _at));

        foreach (var recipient in new[] { postAuthor, parentAuthor, mentioned })
        {
            await ChangedAsync(recipient);
        }

        Assert.DoesNotContain(_realtime.Published, e => e.Topic == RealtimeTopic.Account(actor));
    }

    private static Guid NewAccount() => Guid.NewGuid();

    private async Task MuteAsync(params MutedThread[] threads)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        db.MutedThreads.AddRange(threads);
        await db.SaveChangesAsync(Ct);
    }

    // Waits until the account's topic has heard that its notifications changed.
    private async Task ChangedAsync(Guid account)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (!_realtime.Published.Any(e => e.Topic == RealtimeTopic.Account(account)
            && e.Type == "notifications.changed" && e.Data is null))
        {
            Assert.True(DateTime.UtcNow < deadline, $"account:{account} heard nothing in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    // Publishes the event and waits until the consumer of the Notifications schema has handled it: its inbox record is
    // marked consumed in the same transaction as the notifications.
    private async Task<Guid> PublishAsync<T>(T message)
        where T : class
    {
        var messageId = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(message, c => c.MessageId = messageId, Ct);
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
                if (await db.Set<InboxState>().AnyAsync(i => i.MessageId == messageId && i.Consumed != null, Ct))
                {
                    return messageId;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"{typeof(T).Name} was not handled in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    private async Task<IReadOnlyList<Notification>> NotificationsOfAsync(Guid account)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Notifications.AsNoTracking()
            .Where(n => n.RecipientAccountId == account)
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Type)
            .ToListAsync(Ct);
    }
}
