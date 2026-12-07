using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Posts;
using Platform.Modules.Preferences;
using Platform.Modules.Preferences.Blocks;
using Platform.Modules.Preferences.Hidden;
using Platform.Testing.Containers;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-07 (FR-NOTIFY, ADR-0213): the weekly digest in the real workers host — sent by the schedule to who turned it on,
/// once, with the posts of the week the person did not open and may see.
/// </summary>
public sealed class DigestMailTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string _address = "anna@example.test";

    // Saturday, 12 December 2026, 10:00 in Moscow.
    private static readonly DateTimeOffset _moment = new(2026, 12, 12, 7, 0, 0, TimeSpan.Zero);
    private NotificationMailHost _host = null!;
    private Guid _anna;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await NotificationMailHost.StartAsync(postgres, _moment.AddDays(-2), schedule: true);
        _anna = await _host.PersonAsync("Анна", _address);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task TheWorkerSendsItByTheScheduleOnce()
    {
        await _host.ChooseAsync(_anna, NotificationEvent.Digest, NotificationChannel.Mail, true);
        // Nobody who did not ask for it gets it.
        await _host.PersonAsync("Вера", "vera@example.test");
        await PostsAsync(3);

        _host.Clock.SetUtcNow(_moment.AddMinutes(-1));
        Assert.Equal(0, await _host.PassAsync());

        // The hosted service ticks by the clock of the host; the test only moves the clock.
        await NotificationMailHost.EventuallyAsync(() =>
        {
            _host.Clock.Advance(TimeSpan.FromMinutes(1));
            return Task.FromResult(_host.Sent.Count > 0);
        });
        Assert.Equal(0, (await Task.WhenAll(_host.PassAsync(), _host.PassAsync())).Sum());

        var letter = Assert.Single(await _host.DeliveredAsync(1));
        Assert.Equal((_address, "digest"), (letter.To, letter.Template));
        Assert.Equal("Подборка недели: Пост 2", letter.Subject);
        Assert.Contains($"{NotificationMailHost.Site}/settings/notifications", letter.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReadersFeedsAndHistoryAreKeptTo()
    {
        await _host.ChooseAsync(_anna, NotificationEvent.Digest, NotificationChannel.Mail, true);
        var now = _host.Clock.GetUtcNow();
        var hiddenTopic = Guid.CreateVersion7(now);
        var subscribed = Subsite.CreateTopic("Подписка", "subscribed", Guid.NewGuid(), now);
        await _host.UseAsync<BlogsDbContext>(async db =>
        {
            db.Subsites.Add(subscribed);
            await db.Subscriptions.AddAsync(Subscription.Create(_anna, subscribed.Id, now), Ct);
        });

        await PostAsync("Обычный", 5);
        await PostAsync("Из подписки", 1, subscribed.Id);
        await PostAsync("Ещё один", 3);
        await _host.PostAsync(_anna, "Свой", 90);
        await PostAsync(null, 90);
        var opened = await PostAsync("Открытый", 90);
        await PostAsync("Скрытая тема", 90, hiddenTopic);
        var blocked = await _host.PersonAsync("Чужой");
        await _host.PostAsync(blocked, "Заблокированный", 90);
        var excluded = await PostAsync("Убранный из лент", 90);
        var warned = await PostAsync("С предупреждением", 90);
        var frozen = await _host.PersonAsync("Холодный");
        await _host.PostAsync(frozen, "Замороженный", 90);
        var prolific = await _host.PersonAsync("Плодовитый");
        foreach (var n in Enumerable.Range(1, 3))
        {
            await _host.PostAsync(prolific, $"Серия {n}", 30 - n);
        }

        await _host.UseAsync<PostsDbContext>(async db =>
        {
            db.ViewedPosts.Add(new ViewedPost { AccountId = _anna, PostId = opened, ViewedAt = now });
            (await db.Posts.SingleAsync(p => p.Id == warned, Ct)).Warn("Осторожно", now);
        });
        await _host.UseAsync<PreferencesDbContext>(async db =>
        {
            db.HiddenTopics.Add(new HiddenTopic { OwnerAccountId = _anna, BlogId = hiddenTopic, HiddenAt = now });
            await db.BlockedAccounts.AddAsync(
                new BlockedAccount { OwnerAccountId = _anna, AccountId = blocked, BlockedAt = now }, Ct);
        });
        await _host.UseAsync<ModerationDbContext>(db => db.Sanctions.AddAsync(Sanction.Put(
            excluded, Guid.NewGuid(), SanctionKinds.FeedExclusion, "spam", null, null, Guid.NewGuid(), now), Ct).AsTask());
        await _host.UseAsync<BlogsDbContext>(async db =>
            (await db.Subsites.SingleAsync(s => s.OwnerAccountId == frozen, Ct)).Freeze(now));

        await SendAsync();

        var letter = Assert.Single(await _host.DeliveredAsync(1));
        Assert.Equal(
            ["Из подписки", "Серия 1", "Серия 2", "Обычный", "Ещё один"],
            letter.TextBody.Split('\n').Where(l => l.StartsWith("— ", StringComparison.Ordinal)).Select(l => l[2..]));
        Assert.Contains("Автор · Подписка", letter.TextBody, StringComparison.Ordinal);
        // Its link unsubscribes from the digest alone (E12-08, ADR-0214).
        Assert.Equal(
            (_anna, MailList.Digest),
            _host.Services.GetRequiredService<UnsubscribeTokens>().Read(letter.UnsubscribeUrl!.Split("?token=")[1]));
    }

    [Fact]
    public async Task TooFewPostsOfTheWeekAreNoLetter()
    {
        await _host.ChooseAsync(_anna, NotificationEvent.Digest, NotificationChannel.Mail, true);
        await PostsAsync(NotificationMailRules.DigestMinPosts - 1);

        await SendAsync();

        await _host.UseAsync<NotificationsDbContext>(async db =>
            Assert.Equal(_moment, (await db.MailStates.SingleAsync(Ct)).LastDigestAt));
        Assert.Empty(_host.Sent);
    }

    [Fact]
    public async Task WhoTurnsItOnAfterItsMomentWaitsForTheNext()
    {
        await PostsAsync(3);
        _host.Clock.SetUtcNow(_moment.AddHours(1));
        await _host.ChooseAsync(_anna, NotificationEvent.Digest, NotificationChannel.Mail, true);

        Assert.Equal(0, await _host.PassAsync());
        Assert.Empty(_host.Sent);
    }

    private async Task PostsAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await PostAsync($"Пост {i}", i);
        }
    }

    private async Task<Guid> PostAsync(string? title, int rating, Guid? blog = null) =>
        await _host.PostAsync(await _host.PersonAsync("Автор"), title, rating, blog);

    // Whether the hosted service or the test makes the pass, the account is marked after it.
    private async Task SendAsync()
    {
        _host.Clock.SetUtcNow(_moment.AddMinutes(5));
        await NotificationMailHost.EventuallyAsync(async () =>
        {
            await _host.PassAsync();
            var marked = false;
            await _host.UseAsync<NotificationsDbContext>(async db => marked = await db.MailStates.AnyAsync(Ct));
            return marked;
        });
    }
}
