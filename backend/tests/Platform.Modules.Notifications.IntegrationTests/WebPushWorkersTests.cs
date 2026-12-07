using System.Text.Json;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Notifications.Push;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Reactions.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-06 (FR-NOTIFY, ADR-0200): the real workers host (in-memory bus) with the fake push. A new notification goes to
/// every browser its recipient subscribed, as its id alone — the service worker opens the page of that notification;
/// a browser the push service has dropped (404 or 410) is deleted, the others stay; a deleted account loses its browsers.
/// E12-05 (ADR-0212): a type turned off in a channel does not come through it, and each channel stands on its own.
/// </summary>
public sealed class WebPushWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset _at = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeWebPushSender Push => _host.Services.GetRequiredService<FakeWebPushSender>();

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        _host = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory", "--Media:Storage:Provider", "InMemory",
                "--Mail:Provider", "InMemory", "--Notifications:WebPush:Provider", "Fake", $"--ConnectionStrings:Platform={database}"]).Build();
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

    [Fact]
    public async Task ANewNotificationGoesToEveryBrowserOfItsRecipient()
    {
        var author = Guid.NewGuid();
        var someone = Guid.NewGuid();
        await SubscribeAsync(author, "https://push.example.test/phone", "https://push.example.test/laptop");
        await SubscribeAsync(someone, "https://push.example.test/other");

        await CommentAsync(author);

        await EventuallyAsync(() => Push.Sent.Count == 2);
        var notification = Assert.Single(await NotificationsOfAsync(author));
        Assert.Equal(
            ["https://push.example.test/laptop", "https://push.example.test/phone"],
            Push.Sent.Select(p => p.Target.Endpoint).Order());
        Assert.All(Push.Sent, p =>
        {
            Assert.Equal("key", p.Target.P256dh);
            Assert.Equal(notification.Id, JsonDocument.Parse(p.Payload).RootElement.GetProperty("id").GetGuid());
        });
    }

    [Fact]
    public async Task ABrowserThePushServiceDroppedIsDeleted()
    {
        var author = Guid.NewGuid();
        await SubscribeAsync(author, "https://push.example.test/gone", "https://push.example.test/down", "https://push.example.test/live");
        Push.Gone["https://push.example.test/gone"] = true;
        Push.Failing["https://push.example.test/down"] = true;

        await CommentAsync(author);

        await EventuallyAsync(() => Push.Sent.Any(p => p.Target.Endpoint == "https://push.example.test/live"));
        await EventuallyAsync(async () => (await BrowsersOfAsync(author)).Count == 2);
        Assert.Equal(
            ["https://push.example.test/down", "https://push.example.test/live"],
            (await BrowsersOfAsync(author)).Order());
    }

    [Fact]
    public async Task ADeletedAccountLosesItsBrowsers()
    {
        var deleted = Guid.NewGuid();
        var other = Guid.NewGuid();
        await SubscribeAsync(deleted, "https://push.example.test/deleted");
        await SubscribeAsync(other, "https://push.example.test/kept");

        await PublishAndWaitAsync(new AccountDeleted(deleted, _at));

        Assert.Empty(await BrowsersOfAsync(deleted));
        Assert.Single(await BrowsersOfAsync(other));
    }

    [Fact]
    public async Task ATypeOffForPushStaysOnTheSiteAndIsNotPushed()
    {
        var author = Guid.NewGuid();
        await SubscribeAsync(author, "https://push.example.test/phone");
        await ChooseAsync(author, NotificationEvent.PostComments, NotificationChannel.Push, false);
        await ChooseAsync(author, NotificationEvent.Reactions, NotificationChannel.Push, true);

        await CommentAsync(author);
        await LikeAsync(author);

        await EventuallyAsync(() => Push.Sent.Count > 0);
        var saved = await NotificationsOfAsync(author);
        Assert.Equal(2, saved.Count);
        Assert.All(saved, n => Assert.True(n.OnSite));
        Assert.Equal(saved.Single(n => n.Type == NotificationType.Reaction).Id, PushedId(Assert.Single(Push.Sent)));
    }

    [Fact]
    public async Task ReactionsAreNotPushedByDefault()
    {
        var author = Guid.NewGuid();
        await SubscribeAsync(author, "https://push.example.test/phone");

        await LikeAsync(author);
        await CommentAsync(author);

        await EventuallyAsync(() => Push.Sent.Count > 0);
        var comment = (await NotificationsOfAsync(author)).Single(n => n.Type == NotificationType.PostComment);
        Assert.Equal(comment.Id, PushedId(Assert.Single(Push.Sent)));
    }

    [Fact]
    public async Task ATypeOffOnTheSiteStillComesByPush()
    {
        var author = Guid.NewGuid();
        await SubscribeAsync(author, "https://push.example.test/phone");
        await ChooseAsync(author, NotificationEvent.PostComments, NotificationChannel.Site, false);

        await CommentAsync(author);

        await EventuallyAsync(() => Push.Sent.Count > 0);
        var kept = Assert.Single(await NotificationsOfAsync(author));
        Assert.False(kept.OnSite);
        Assert.Equal(kept.Id, PushedId(Assert.Single(Push.Sent)));
    }

    // Nothing to show and no one to send to: no row is kept, and no page is told.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATypeNoChannelDeliversIsNotWritten(bool pushOff)
    {
        var author = Guid.NewGuid();
        await ChooseAsync(author, NotificationEvent.PostComments, NotificationChannel.Site, false);
        if (pushOff)
        {
            await SubscribeAsync(author, "https://push.example.test/phone");
            await ChooseAsync(author, NotificationEvent.PostComments, NotificationChannel.Push, false);
        }

        await CommentAsync(author);

        Assert.Empty(await NotificationsOfAsync(author));
        Assert.Empty(Push.Sent);
    }

    [Fact]
    public async Task OnlyThePagesOfANotificationOnTheSiteAreTold()
    {
        var offSite = Guid.NewGuid();
        var onSite = Guid.NewGuid();
        await SubscribeAsync(offSite, "https://push.example.test/phone");
        await ChooseAsync(offSite, NotificationEvent.PostComments, NotificationChannel.Site, false);
        await using var scope = _host.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<NotificationWriter>();

        var told = await writer.AddAsync(
            [.. NotificationRules.ForComment(Comment(offSite)), .. NotificationRules.ForComment(Comment(onSite))], Ct);

        Assert.Equal([onSite], told);
    }

    [Fact]
    public async Task ADeletedAccountLosesItsSettings()
    {
        var deleted = Guid.NewGuid();
        var other = Guid.NewGuid();
        await ChooseAsync(deleted, NotificationEvent.Reactions, NotificationChannel.Site, false);
        await ChooseAsync(other, NotificationEvent.Reactions, NotificationChannel.Site, false);

        await PublishAndWaitAsync(new AccountDeleted(deleted, _at));

        await using var scope = _host.Services.CreateAsyncScope();
        var left = await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Choices.ToListAsync(Ct);
        Assert.Equal(other, Assert.Single(left).AccountId);
    }

    private static Guid PushedId((WebPushTarget Target, string Payload) push) =>
        JsonDocument.Parse(push.Payload).RootElement.GetProperty("id").GetGuid();

    private async Task ChooseAsync(Guid account, NotificationEvent row, NotificationChannel channel, bool enabled)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        db.Choices.Add(new NotificationChoice
        {
            AccountId = account,
            Event = row,
            Channel = channel,
            Enabled = enabled,
            UpdatedAt = _at,
        });
        await db.SaveChangesAsync(Ct);
    }

    private Task LikeAsync(Guid postAuthor)
    {
        var post = Guid.CreateVersion7(_at);
        return PublishAndWaitAsync(new ReactionPut("post", post, post, postAuthor, Guid.NewGuid(), "like", _at));
    }

    private Task CommentAsync(Guid postAuthor) => PublishAndWaitAsync(Comment(postAuthor));

    private static CommentPosted Comment(Guid postAuthor) =>
        new(Guid.CreateVersion7(_at), Guid.CreateVersion7(_at), postAuthor, Guid.NewGuid(), null, null, [], _at);

    private async Task SubscribeAsync(Guid account, params string[] endpoints)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        foreach (var endpoint in endpoints)
        {
            db.PushSubscriptions.Add(new WebPushSubscription
            {
                Id = Guid.CreateVersion7(),
                AccountId = account,
                Endpoint = endpoint,
                P256dh = "key",
                Auth = "auth",
                CreatedAt = _at,
            });
        }

        await db.SaveChangesAsync(Ct);
    }

    private async Task<List<string>> BrowsersOfAsync(Guid account)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().PushSubscriptions.AsNoTracking()
            .Where(s => s.AccountId == account)
            .Select(s => s.Endpoint)
            .ToListAsync(Ct);
    }

    private async Task<List<Notification>> NotificationsOfAsync(Guid account)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Notifications.AsNoTracking()
            .Where(n => n.RecipientAccountId == account)
            .ToListAsync(Ct);
    }

    // Publishes the event and waits until the consumer of the Notifications schema has marked it consumed.
    private async Task PublishAndWaitAsync<T>(T message)
        where T : class
    {
        var messageId = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(message, c => c.MessageId = messageId, Ct);
        await EventuallyAsync(async () =>
        {
            await using var scope = _host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Set<InboxState>()
                .AnyAsync(i => i.MessageId == messageId && i.Consumed != null, Ct);
        });
    }

    private static Task EventuallyAsync(Func<bool> done) => EventuallyAsync(() => Task.FromResult(done()));

    private static async Task EventuallyAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (!await done())
        {
            Assert.True(DateTime.UtcNow < deadline, $"nothing happened in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
