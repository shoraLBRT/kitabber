using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Comments;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Posts;
using Platform.Modules.Preferences;
using Platform.Modules.Preferences.Blocks;
using Platform.Testing.Containers;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-07 (FR-NOTIFY, ADR-0213): the instant mails in the real workers host. What was read on the site is not mailed; what
/// came together is one letter; everything the recipient may no longer see or no longer wants is left out at the moment of
/// sending; a repeat and a second instance send nothing more.
/// </summary>
public sealed class InstantMailTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string _address = "anna@example.test";
    private static readonly DateTimeOffset _start = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private NotificationMailHost _host = null!;
    private Guid _anna;
    private Guid _boris;
    private Guid _post;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await NotificationMailHost.StartAsync(postgres, _start);
        _anna = await _host.PersonAsync("Анна", _address);
        _boris = await _host.PersonAsync("Борис");
        _post = await _host.PostAsync(_boris, "Про <b>горы</b>");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task AnUnreadReplyIsMailedAfterTheDelay()
    {
        var reply = await ReplyAsync();

        Assert.Equal(0, await _host.PassAsync());
        _host.Clock.Advance(NotificationMailRules.Delay);
        Assert.Equal(1, await _host.PassAsync());

        var letter = Assert.Single(await _host.DeliveredAsync(1));
        Assert.Equal(_address, letter.To);
        Assert.Equal("Борис ответил на ваш комментарий: «Про <b>горы</b>»", letter.Subject);
        Assert.Contains($"{NotificationMailHost.Site}/u/-/{_post}#comment-{reply}", letter.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>горы</b>", letter.HtmlBody, StringComparison.Ordinal);
        Assert.All([letter.TextBody, letter.HtmlBody], body =>
        {
            Assert.Contains($"{NotificationMailHost.Site}/settings/notifications", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Секретный текст", body, StringComparison.Ordinal);
        });
    }

    // E12-08, ADR-0214: the signed address in the text, the HTML and the headers; it names the account and the list only.
    [Fact]
    public async Task TheLetterCarriesItsUnsubscribeLink()
    {
        await ReplyAsync();
        _host.Clock.Advance(NotificationMailRules.Delay);
        await _host.PassAsync();

        var letter = Assert.Single(await _host.DeliveredAsync(1));
        var prefix = $"{NotificationMailHost.Site}/unsubscribe?token=";
        Assert.StartsWith(prefix, letter.UnsubscribeUrl, StringComparison.Ordinal);
        Assert.Contains(letter.UnsubscribeUrl!, letter.TextBody, StringComparison.Ordinal);
        Assert.Contains($"href=\"{letter.UnsubscribeUrl}\"", letter.HtmlBody, StringComparison.Ordinal);
        Assert.Equal(
            (_anna, MailList.Notifications),
            _host.Services.GetRequiredService<UnsubscribeTokens>().Read(letter.UnsubscribeUrl![prefix.Length..]));
    }

    [Fact]
    public async Task WhatWasReadOnTheSiteIsNotMailed()
    {
        var read = await ReplyAsync();
        await _host.UseAsync<NotificationsDbContext>(db =>
            db.Notifications.ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAt, _start), Ct));
        var unread = await ReplyAsync();

        _host.Clock.Advance(NotificationMailRules.Delay);
        Assert.Equal(1, await _host.PassAsync());

        var letter = Assert.Single(await _host.DeliveredAsync(1));
        Assert.Contains($"#comment-{unread}", letter.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain($"#comment-{read}", letter.TextBody, StringComparison.Ordinal);
        await NothingWaitsAsync();
    }

    [Fact]
    public async Task ABusyThreadIsOneLetterAndTheNextComesNoSoonerThanTheGap()
    {
        for (var i = 0; i < NotificationMailRules.MaxRows + 2; i++)
        {
            await ReplyAsync();
        }

        _host.Clock.Advance(NotificationMailRules.Delay);
        Assert.Equal(1, await _host.PassAsync());
        await _host.DeliveredAsync(1);
        await ReplyAsync();
        _host.Clock.Advance(NotificationMailRules.Delay);
        Assert.Equal(0, await _host.PassAsync());
        _host.Clock.Advance(NotificationMailRules.Gap - NotificationMailRules.Delay);
        Assert.Equal(1, await _host.PassAsync());

        var letters = await _host.DeliveredAsync(2);
        Assert.Equal("Новых уведомлений: 12", letters[0].Subject);
        Assert.Contains("И ещё уведомлений: 2.", letters[0].TextBody, StringComparison.Ordinal);
        Assert.StartsWith("Борис ответил", letters[1].Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoInstancesAndARepeatSendOneLetter()
    {
        await ReplyAsync();
        _host.Clock.Advance(NotificationMailRules.Delay);

        var sent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _host.PassAsync()));
        Assert.Equal(1, sent.Sum());
        _host.Clock.Advance(NotificationMailRules.Gap);
        Assert.Equal(0, await _host.PassAsync());

        await _host.DeliveredAsync(1);
    }

    [Theory]
    [InlineData("comment deleted")]
    [InlineData("comment held")]
    [InlineData("post deleted")]
    [InlineData("post unpublished")]
    [InlineData("post blocked by law")]
    [InlineData("actor blocked")]
    [InlineData("mail turned off")]
    [InlineData("thread muted")]
    [InlineData("frozen")]
    [InlineData("deletion asked")]
    [InlineData("address not confirmed")]
    [InlineData("too old")]
    public async Task WhatMayNotOrNeedNotBeMailedIsDropped(string reason)
    {
        var reply = await ReplyAsync();
        var now = _host.Clock.GetUtcNow();
        await (reason switch
        {
            "comment deleted" => _host.UseAsync<CommentsDbContext>(async db =>
                (await db.Comments.SingleAsync(c => c.Id == reply, Ct)).Delete(now)),
            "comment held" => _host.UseAsync<CommentsDbContext>(async db =>
                (await db.Comments.SingleAsync(c => c.Id == reply, Ct)).Hold(now)),
            "post deleted" => _host.UseAsync<PostsDbContext>(async db =>
                (await db.Posts.SingleAsync(p => p.Id == _post, Ct)).Delete(now)),
            "post unpublished" => _host.UseAsync<PostsDbContext>(db =>
                db.Posts.ExecuteUpdateAsync(set => set.SetProperty(p => p.Status, PostStatus.Draft), Ct)),
            "post blocked by law" => _host.UseAsync<ModerationDbContext>(db => db.Sanctions.AddAsync(
                Sanction.Put(_post, _boris, SanctionKinds.LegalBlock, "illegal", null, null, Guid.NewGuid(), now), Ct).AsTask()),
            "actor blocked" => _host.UseAsync<PreferencesDbContext>(db => db.BlockedAccounts.AddAsync(
                new BlockedAccount { OwnerAccountId = _anna, AccountId = _boris, BlockedAt = now }, Ct).AsTask()),
            "mail turned off" => _host.ChooseAsync(_anna, NotificationEvent.CommentReplies, NotificationChannel.Mail, false),
            "thread muted" => _host.UseAsync<NotificationsDbContext>(db => db.MutedThreads.AddAsync(
                new Threads.MutedThread { AccountId = _anna, PostId = _post, MutedAt = now }, Ct).AsTask()),
            "frozen" => AccountAsync(a => a.Freeze(now)),
            "deletion asked" => AccountAsync(a => a.RequestDeletion(AccountContentFates.Anonymize, now)),
            "address not confirmed" => _host.UseAsync<IdentityDbContext>(db =>
                db.Accounts.ExecuteUpdateAsync(set => set.SetProperty(a => a.EmailConfirmedAt, (DateTimeOffset?)null), Ct)),
            _ => Task.CompletedTask,
        });

        _host.Clock.Advance(reason == "too old" ? NotificationMailRules.MaxAge : NotificationMailRules.Delay);

        Assert.Equal(0, await _host.PassAsync());
        await NothingWaitsAsync();
    }

    // The address is read by the Identity module at the moment of delivery.
    [Fact]
    public async Task ALetterToAnAccountFrozenMeanwhileIsNotDelivered()
    {
        await AccountAsync(a => a.Freeze(_start));
        var other = await _host.PersonAsync("Вера", "vera@example.test");
        var bus = _host.Services.GetRequiredService<MassTransit.IBus>();

        await bus.Publish(new SendAccountEmail(Guid.NewGuid(), _anna, "notifications", "s", "t", "h"), Ct);
        await bus.Publish(new SendAccountEmail(Guid.NewGuid(), other, "notifications", "s", "t", "h"), Ct);

        Assert.Equal("vera@example.test", Assert.Single(await _host.DeliveredAsync(1)).To);
    }

    // A decision about the person's own content is told although the post is gone, without its title.
    [Fact]
    public async Task ADecisionOfModerationIsMailedWithItsReason()
    {
        var post = await _host.PostAsync(_anna, "Мой пост");
        await _host.UseAsync<PostsDbContext>(async db =>
            (await db.Posts.SingleAsync(p => p.Id == post, Ct)).Delete(_start));
        await _host.PublishAsync(new PostSanctioned(
            SanctionId: Guid.NewGuid(),
            PostId: post,
            AuthorAccountId: _anna,
            Kind: SanctionKinds.Deletion,
            Reason: "Спам и обман",
            Note: "Слова модератора",
            OccurredAt: _start,
            Rule: "4"));

        _host.Clock.Advance(NotificationMailRules.Delay);
        Assert.Equal(1, await _host.PassAsync());

        var letter = Assert.Single(await _host.DeliveredAsync(1));
        Assert.Equal("Модерация удалила ваш пост. Причина: Спам и обман (пункт 4 правил)", letter.Subject);
        Assert.DoesNotContain("Слова модератора", letter.TextBody, StringComparison.Ordinal);
    }

    // A comment a moderator deleted (E15-04b, ADR-0225) is not shown any more: the letter leads to its post.
    [Fact]
    public async Task ASanctionOnACommentIsMailedWithItsReasonAndLeadsToThePost()
    {
        var post = await _host.PostAsync(_boris, "Чужой пост");
        await _host.PublishAsync(new PostSanctioned(
            SanctionId: Guid.NewGuid(),
            PostId: post,
            AuthorAccountId: _anna,
            Kind: SanctionKinds.CommentDeletion,
            Reason: "Оскорбления и травля",
            Note: null,
            OccurredAt: _start,
            Rule: "2",
            CommentId: Guid.NewGuid()));

        _host.Clock.Advance(NotificationMailRules.Delay);
        Assert.Equal(1, await _host.PassAsync());

        var letter = Assert.Single(await _host.DeliveredAsync(1));
        Assert.StartsWith("Модерация удалила ваш комментарий", letter.Subject, StringComparison.Ordinal);
        Assert.Contains("Оскорбления и травля (пункт 2 правил)", letter.Subject, StringComparison.Ordinal);
        Assert.Contains($"/u/-/{post}", letter.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("#comment-", letter.TextBody, StringComparison.Ordinal);
    }

    // Each channel stands on its own (ADR-0212): the row is kept off the feed for the letter, if there is an address for it.
    [Fact]
    public async Task ATypeOffOnTheSiteStillComesByMail()
    {
        await _host.ChooseAsync(_anna, NotificationEvent.CommentReplies, NotificationChannel.Site, false);
        await _host.ChooseAsync(_boris, NotificationEvent.CommentReplies, NotificationChannel.Site, false);
        await ReplyAsync();
        await ReplyAsync(to: _boris, from: _anna);

        _host.Clock.Advance(NotificationMailRules.Delay);
        Assert.Equal(1, await _host.PassAsync());

        Assert.Equal(_address, Assert.Single(await _host.DeliveredAsync(1)).To);
        await _host.UseAsync<NotificationsDbContext>(async db =>
        {
            var kept = Assert.Single(await db.Notifications.AsNoTracking().ToListAsync(Ct));
            Assert.Equal((_anna, false), (kept.RecipientAccountId, kept.OnSite));
        });
    }

    [Fact]
    public async Task ADeletedAccountLeavesNothingOfItsLetters()
    {
        await ReplyAsync();
        _host.Clock.Advance(NotificationMailRules.Delay);
        await _host.PassAsync();
        await ReplyAsync();

        await _host.PublishAsync(new AccountDeleted(_anna, _start));

        await NothingWaitsAsync();
        await _host.UseAsync<NotificationsDbContext>(async db => Assert.Empty(await db.MailStates.ToListAsync(Ct)));
    }

    private async Task<Guid> ReplyAsync(Guid? to = null, Guid? from = null)
    {
        var now = _host.Clock.GetUtcNow();
        var recipient = to ?? _anna;
        var author = from ?? _boris;
        var parent = Comment.CreateNative(recipient, _post, null, "Комментарий", now);
        var reply = Comment.CreateNative(author, _post, parent, "Секретный текст", now);
        await _host.UseAsync<CommentsDbContext>(db => db.Comments.AddRangeAsync([parent, reply], Ct));
        // Named as the post's author too, so that only the reply is told.
        await _host.PublishAsync(new CommentPosted(reply.Id, _post, author, author, parent.Id, recipient, [], now));
        return reply.Id;
    }

    private Task AccountAsync(Action<Account> change) =>
        _host.UseAsync<IdentityDbContext>(async db => change(await db.Accounts.SingleAsync(a => a.Id == _anna, Ct)));

    private Task NothingWaitsAsync() =>
        _host.UseAsync<NotificationsDbContext>(async db => Assert.Empty(await db.WaitingMails.ToListAsync(Ct)));
}

/// <summary>E12-07 (ADR-0213): without the address of the site no mail is written and nothing waits for one.</summary>
public sealed class MailsOffTests(PostgresFixture postgres)
{
    [Fact]
    public async Task NothingWaitsForALetterThatIsNeverSent()
    {
        await using var host = await NotificationMailHost.StartAsync(postgres, DateTimeOffset.UtcNow, site: null);
        var anna = await host.PersonAsync("Анна", "anna@example.test");

        await host.PublishAsync(new CommentPosted(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), anna, [], host.Clock.GetUtcNow()));

        await host.UseAsync<NotificationsDbContext>(async db =>
        {
            Assert.NotEmpty(await db.Notifications.ToListAsync(TestContext.Current.CancellationToken));
            Assert.Empty(await db.WaitingMails.ToListAsync(TestContext.Current.CancellationToken));
        });
    }
}
