using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media;
using Platform.Modules.Moderation;
using Platform.Modules.Polls;
using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-19 (FR-TG-8, ADR-0257): the real workers host hands an asked announcement to the gateway — the bot publishes the
/// title, the excerpt and the link to the post — and settles it by the gateway's answer. The bot's message never comes
/// back as a new post of the channel, even with the relay set to publish everything. A channel whose announcements were
/// turned off meanwhile gets nothing.
/// </summary>
public sealed class TelegramAnnouncementWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const long _channelId = -1001000000203;
    private const string _site = "https://example.org";
    private static readonly string _channel = _channelId.ToString(CultureInfo.InvariantCulture);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private readonly RecordingGateway _gateway = new();
    private readonly Guid _author = Guid.CreateVersion7();
    private IHost _host = null!;
    private Guid _blog;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Mail:Provider", "InMemory", $"--{PostsSettings.TelegramAnnouncementSiteUrlKey}", _site,
                $"--ConnectionStrings:Platform={database}"]);
        builder.Services.AddSingleton<ITelegramGateway>(_gateway);
        _host = builder.Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PollsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Database.MigrateAsync(Ct);
                var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
                var blog = Subsite.CreatePersonal(_author, DateTimeOffset.UtcNow);
                var channel = BlogChannel.Link(blog.Id, _channel, new Uri("https://t.me/sadovnik_announce"), DateTimeOffset.UtcNow);
                channel.ChangeAnnouncements(true);
                channel.ChangeRelayMode(ChannelRelayMode.Auto);
                blogs.Subsites.Add(blog);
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
    public async Task TheBotAnnouncesTitleExcerptAndLinkAndItsMessageIsNotCarriedBack()
    {
        var (post, announcement) = await AskAsync();

        var command = await CommandAsync();
        Assert.Equal((announcement, _channelId), (command.RequestId, command.ChannelId));
        Assert.Equal(("Полив в жару", "Поливаем вечером, под корень."), (command.Title, command.Excerpt));
        Assert.Equal(new Uri($"{_site}/u/-/{post}"), command.Url);
        Assert.Equal(TelegramAnnouncementRules.LinkText, command.LinkText);

        await ConsumedAsync(await PublishAsync(new TelegramAnnouncementSent(announcement, _channelId, 500)));
        var row = await AnnouncementAsync(announcement);
        Assert.Equal((TelegramAnnouncementStatus.Sent, 500), (row.Status, row.MessageId));

        // Telegram tells the bot of its own post: the relay, which publishes every new post, leaves it alone.
        await ConsumedAsync(await PublishAsync(Message(500)));
        await ConsumedAsync(await PublishAsync(Message(501)));
        await using var scope = _host.Services.CreateAsyncScope();
        Assert.Equal(
            [501],
            await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramRelays.AsNoTracking()
                .Select(r => r.Message).ToListAsync(Ct));
    }

    [Fact]
    public async Task ARefusedAnnouncementFailsWithItsReason()
    {
        var (_, announcement) = await AskAsync();
        await CommandAsync();

        await ConsumedAsync(await PublishAsync(
            new TelegramAnnouncementNotSent(announcement, _channelId, TelegramAnnouncementFailure.NoAccess)));

        var row = await AnnouncementAsync(announcement);
        Assert.Equal((TelegramAnnouncementStatus.Failed, TelegramAnnouncementFailureReason.NoAccess), (row.Status, row.Failure));
    }

    [Fact]
    public async Task AChannelWhoseAnnouncementsWereTurnedOffGetsNothing()
    {
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            (await blogs.Channels.SingleAsync(c => c.Channel == _channel, Ct)).ChangeAnnouncements(false);
            await blogs.SaveChangesAsync(Ct);
        }

        var (_, announcement) = await AskAsync();

        var row = await AnnouncementAsync(announcement);
        Assert.Equal((TelegramAnnouncementStatus.Failed, TelegramAnnouncementFailureReason.Off), (row.Status, row.Failure));
        Assert.Empty(_gateway.Announcements);
    }

    // A published post of the author and its announcement asked for, as the API leaves them; waits until it is handled.
    private async Task<(Guid Post, Guid Announcement)> AskAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var post = Post.CreateDraft(
            _author, _blog, "Полив в жару",
            """{"version": 1, "blocks": [{"id": "p1", "type": "paragraph", "data": {"text": "Поливаем вечером, под корень."}}]}""",
            now);
        post.Publish(now);
        var announcement = TelegramAnnouncement.Request(post.Id, _channel, _author, now);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            db.Posts.Add(post);
            db.TelegramAnnouncements.Add(announcement);
            await db.SaveChangesAsync(Ct);
        }

        await ConsumedAsync(await PublishAsync(new TelegramAnnouncementRequested(announcement.Id)));
        return (post.Id, announcement.Id);
    }

    private static TelegramMessageReceived Message(int id) => new()
    {
        UpdateId = id,
        ReceivedAt = DateTimeOffset.UtcNow,
        Chat = new TelegramChat(_channelId, TelegramChatKind.Channel, "Записки садовника", "sadovnik_announce"),
        MessageId = id,
        SentAt = DateTimeOffset.UtcNow,
        Text = $"Пост канала {id}",
    };

    private async Task<Guid> PublishAsync(object message)
    {
        var id = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(message, message.GetType(), context => context.MessageId = id, Ct);
        return id;
    }

    private async Task<SendTelegramAnnouncement> CommandAsync()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (!_gateway.Announcements.TryPeek(out _))
        {
            await Task.Delay(100, deadline.Token);
        }

        _gateway.Announcements.TryPeek(out var command);
        return command!;
    }

    private async Task<TelegramAnnouncement> AnnouncementAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramAnnouncements.AsNoTracking()
            .SingleAsync(a => a.Id == id, Ct);
    }

    // Waits until the Posts module has handled the message (its inbox, ADR-0005).
    private async Task ConsumedAsync(Guid messageId)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Set<InboxState>()
                    .AnyAsync(i => i.MessageId == messageId && i.Consumed != null, Ct))
                {
                    return;
                }
            }

            await Task.Delay(100, deadline.Token);
        }
    }

    // The gateway of the test: it notes the announcements; the test answers them.
    private sealed class RecordingGateway : ITelegramGateway
    {
        public ConcurrentQueue<SendTelegramAnnouncement> Announcements { get; } = new();

        public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) => Task.CompletedTask;

        public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default) => Task.CompletedTask;

        public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default)
        {
            Announcements.Enqueue(command);
            return Task.CompletedTask;
        }
    }
}
