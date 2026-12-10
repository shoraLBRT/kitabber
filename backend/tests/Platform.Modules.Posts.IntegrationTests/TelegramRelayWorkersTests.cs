using System.Collections.Concurrent;
using System.Diagnostics;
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
using Platform.Modules.Media.Storage;
using Platform.Modules.Moderation;
using Platform.Modules.Polls;
using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-09 (FR-TG-4, ADR-0242): the real workers host (in-memory bus and storage) relays the new posts of a linked channel
/// by its mode. «Автоматически» publishes the post within a minute, an album with its copied photos; «по подтверждению»
/// makes the author's draft and a proposal; «выключено» makes nothing. The code of the link and an edit are never
/// carried. The test plays the gateway: it delivers the channel's posts and answers the file copies once they are saved.
/// E19-17 (#232): a relayed post passes the same filters as the author's own — one the antispam rejects is not published
/// but waits as a proposal, one with a stop word waits hidden for a moderator.
/// E19-11 (ADR-0254): an edit in the channel makes a new version of the post — of an album too, and of a post still on its
/// way — unless the author edited the post on the platform: then their text stays and the edit is offered.
/// </summary>
public sealed class TelegramRelayWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const long _channelId = -1001000000078;
    private static readonly string _channel = _channelId.ToString(CultureInfo.InvariantCulture);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);
    private static readonly TelegramChat _chat = new(_channelId, TelegramChatKind.Channel, "Записки садовника", "sadovnik_relay");

    private static readonly byte[] _picture = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly PlayedGateway _gateway = new();
    private readonly Guid _author = Guid.CreateVersion7();
    private readonly CancellationTokenSource _stop = new();
    private IHost _host = null!;
    private Guid _blog;
    private Task _pump = Task.CompletedTask;
    private long _update;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Mail:Provider", "InMemory", $"--{PostsSettings.TelegramImportSweepSecondsKey}", "1",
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
                blogs.Subsites.Add(blog);
                blogs.Channels.Add(BlogChannel.Link(blog.Id, _channel, new Uri("https://t.me/sadovnik_relay"), DateTimeOffset.UtcNow));
                await blogs.SaveChangesAsync(Ct);
                _blog = blog.Id;
            }

            await _host.StartAsync(Ct);
        }, Ct);
        _pump = Task.Run(PumpAsync, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _pump;
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
        _stop.Dispose();
    }

    [Fact]
    public async Task AutomaticallyTheNewPostIsPublishedWithinAMinute()
    {
        await ModeAsync(ChannelRelayMode.Auto);
        var sentAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds());
        var watch = Stopwatch.StartNew();

        await DeliverAsync(Message(40, "Полив в жару\nПоливаем вечером, под корень.", sentAt) with
        {
            Entities = [new TelegramTextEntity("bold", 0, 12)],
        });
        var relay = await SettledAsync(40);
        watch.Stop();

        Assert.Equal(TelegramRelayStatus.Published, relay.Status);
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1), $"published in {watch.Elapsed}");
        var post = await PostAsync(relay.PostId!.Value);
        Assert.Equal((PostStatus.Published, _author, _blog), (post.Status, post.AuthorAccountId, post.BlogId));
        Assert.Equal(("40", "https://t.me/sadovnik_relay/40", sentAt), (post.SourceMessage, post.SourceUrl, post.SourcePublishedAt));
        // A live publication, not an archive: it is published now, not under the date of the original (ADR-0241).
        Assert.True(post.PublishedAt > sentAt);
        Assert.Equal("Полив в жару", post.Title);
    }

    [Fact]
    public async Task AutomaticallyAnAlbumIsOnePostWithItsCopiedPhotos()
    {
        await ModeAsync(ChannelRelayMode.Auto);

        await DeliverAsync(Photo(41, "Первые тюльпаны", "p1"));
        await DeliverAsync(Photo(42, string.Empty, "p2"));
        var relay = await SettledAsync(41);

        Assert.Equal(TelegramRelayStatus.Published, relay.Status);
        var post = await PostAsync(relay.PostId!.Value);
        var gallery = JsonDocument.Parse(post.Body).RootElement.GetProperty("blocks")[0];
        Assert.Equal("gallery", gallery.GetProperty("type").GetString());
        Assert.Equal(2, gallery.GetProperty("data").GetProperty("items").GetArrayLength());
        await using var scope = _host.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.CountAsync(Ct));
    }

    [Fact]
    public async Task AutomaticallyAPostTheFiltersStopIsNotPublishedAsUsual()
    {
        await ModeAsync(ChannelRelayMode.Auto);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var lists = scope.ServiceProvider.GetRequiredService<AntispamLists>();
            await lists.AddAsync(SpamLists.StopWord, "казино", Guid.CreateVersion7(), Ct);
            await lists.AddAsync(SpamLists.SpamDomain, "spam-garden.ru", Guid.CreateVersion7(), Ct);
        }

        await DeliverAsync(Message(60, "Семена со скидкой: spam-garden.ru/sale", DateTimeOffset.UtcNow));
        await DeliverAsync(Message(61, "Лучшее казино для садоводов.", DateTimeOffset.UtcNow));
        var rejected = await SettledAsync(60);
        var held = await SettledAsync(61);

        Assert.Equal((TelegramRelayStatus.Proposed, TelegramRelayReason.Rejected), (rejected.Status, rejected.Reason));
        Assert.Equal(PostStatus.Draft, (await PostAsync(rejected.PostId!.Value)).Status);
        Assert.Equal(TelegramRelayStatus.Published, held.Status);
        await using var read = _host.Services.CreateAsyncScope();
        var item = Assert.Single(await read.ServiceProvider.GetRequiredService<ModerationDbContext>().ReviewItems.AsNoTracking()
            .Where(i => i.ContentId == held.PostId).ToListAsync(Ct));
        Assert.True(item.Held);
        Assert.Contains("stop_word: казино", item.Reasons);
    }

    [Fact]
    public async Task ByConfirmationTheNewPostIsAProposal()
    {
        // «По подтверждению» is the mode of a freshly linked channel (FR-TG-4).
        await DeliverAsync(Message(50, "Черенкуем смородину.", DateTimeOffset.UtcNow));
        var relay = await SettledAsync(50);

        Assert.Equal((TelegramRelayStatus.Proposed, ChannelRelayMode.Confirm, null), (relay.Status, relay.Mode, relay.Reason));
        var post = await PostAsync(relay.PostId!.Value);
        Assert.Equal((PostStatus.Draft, _author, _blog, "50"), (post.Status, post.AuthorAccountId, post.BlogId, post.SourceMessage));
        Assert.Null(post.PublishedAt);
    }

    [Fact]
    public async Task OffNothingIsCreatedAndTheCodeOfTheLinkOrAnEditIsNeverCarried()
    {
        await ModeAsync(ChannelRelayMode.Off);
        await ConsumedAsync(await DeliverAsync(Message(60, "Выключено — ничего не переносим.", DateTimeOffset.UtcNow)));

        await ModeAsync(ChannelRelayMode.Auto);
        await ConsumedAsync(await DeliverAsync(Message(61, "K7QD-3MZP-WX4H", DateTimeOffset.UtcNow)));
        await ConsumedAsync(await DeliverAsync(
            Message(62, "Правка старого поста", DateTimeOffset.UtcNow) with { EditedAt = DateTimeOffset.UtcNow }));
        await DeliverAsync(Message(63, "Последний пост.", DateTimeOffset.UtcNow));
        await SettledAsync(63);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        Assert.Equal(["63"], await db.Posts.Select(p => p.SourceMessage!).ToListAsync(Ct));
        var relays = await db.TelegramRelays.AsNoTracking().OrderBy(r => r.Message).ToListAsync(Ct);
        Assert.Equal(
            [(61, TelegramRelayStatus.Skipped, TelegramRelayReason.LinkCode), (63, TelegramRelayStatus.Published, null)],
            relays.Select(r => (r.Message, r.Status, r.Reason)));
    }

    [Fact]
    public async Task TheFilterAndTheTopicApplyToTheNextPostAtOnce()
    {
        await ModeAsync(ChannelRelayMode.Auto);
        Guid topic;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            var garden = Subsite.CreateTopic("Сад", "garden_relay", Guid.CreateVersion7(), DateTimeOffset.UtcNow);
            blogs.Subsites.Add(garden);
            var channel = await blogs.Channels.SingleAsync(c => c.Channel == _channel, Ct);
            channel.ChangeFilter(new ChannelFilter("сад", ChannelContentKinds.Text, 10));
            channel.ChangeTopic(garden.Id);
            await blogs.SaveChangesAsync(Ct);
            topic = garden.Id;
        }

        await DeliverAsync(Message(70, "Про огород, без тега.", DateTimeOffset.UtcNow));
        await DeliverAsync(Message(71, "#сад", DateTimeOffset.UtcNow));
        await DeliverAsync(Photo(72, "Фото #сад с подписью", "p3") with { AlbumId = null });
        await DeliverAsync(Message(73, "Обрезка яблонь весной #сад", DateTimeOffset.UtcNow));
        var carried = await SettledAsync(73);

        Assert.Equal(TelegramRelayStatus.Published, carried.Status);
        var post = await PostAsync(carried.PostId!.Value);
        Assert.Equal((topic, _author), (post.BlogId, post.AuthorAccountId));
        foreach (var message in new[] { 70, 71, 72 })
        {
            var left = await SettledAsync(message);
            Assert.Equal((TelegramRelayStatus.Skipped, TelegramRelayReason.Filtered), (left.Status, left.Reason));
        }
    }

    [Fact]
    public async Task AnEditInTheChannelMakesANewVersionOfThePost()
    {
        await ModeAsync(ChannelRelayMode.Auto);
        var sentAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var original = Message(90, "Обрезка яблонь\nРежем весной.", sentAt);
        await DeliverAsync(original);
        var postId = (await SettledAsync(90)).PostId!.Value;

        var edit = original with { Text = "Обрезка яблонь\nРежем ранней весной, до сокодвижения.", EditedAt = sentAt.AddMinutes(2) };
        await ConsumedAsync(await DeliverAsync(edit));
        // An older version that comes late changes nothing.
        await ConsumedAsync(await DeliverAsync(original with { Text = "Старая правка", EditedAt = sentAt.AddMinutes(1) }));

        var post = await PostAsync(postId);
        Assert.Contains("до сокодвижения", post.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Старая правка", post.Body, StringComparison.Ordinal);
        Assert.NotNull(post.EditedAt);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var versions = await db.PostVersions.AsNoTracking().Where(v => v.PostId == postId).OrderBy(v => v.Number)
            .Select(v => v.Kind).ToListAsync(Ct);
        Assert.Equal([PostVersionKind.Published, PostVersionKind.Edited], versions);
        var sync = await db.TelegramPostSyncs.AsNoTracking().SingleAsync(s => s.PostId == postId, Ct);
        Assert.Equal((TelegramPostSync.Fingerprint(post.Title, post.Body), false), (sync.SyncedHash, sync.HasOffer));
    }

    [Fact]
    public async Task AnEditOfAnAlbumsPartRemakesTheWholePost()
    {
        await ModeAsync(ChannelRelayMode.Auto);
        var first = Photo(91, "Первые тюльпаны", "e1") with { AlbumId = "album-edit" };
        await DeliverAsync(first);
        await DeliverAsync(Photo(92, string.Empty, "e2") with { AlbumId = "album-edit" });
        var postId = (await SettledAsync(91)).PostId!.Value;

        await ConsumedAsync(await DeliverAsync(
            Photo(92, "И гиацинты", "e2") with { AlbumId = "album-edit", EditedAt = DateTimeOffset.UtcNow.AddMinutes(1) }));

        var post = await PostAsync(postId);
        Assert.Contains("И гиацинты", post.Body, StringComparison.Ordinal);
        var gallery = JsonDocument.Parse(post.Body).RootElement.GetProperty("blocks")[0];
        Assert.Equal(2, gallery.GetProperty("data").GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task APostTheAuthorEditedIsNotOverwrittenButTheEditIsOffered()
    {
        await ModeAsync(ChannelRelayMode.Auto);
        var sentAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var original = Message(93, "Мульча\nКора или солома.", sentAt);
        await DeliverAsync(original);
        var postId = (await SettledAsync(93)).PostId!.Value;
        string authors;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var post = await db.Posts.SingleAsync(p => p.Id == postId, Ct);
            post.Edit(post.BlogId, "Мульча: мой опыт", post.Body, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(Ct);
            authors = post.Body;
        }

        await ConsumedAsync(await DeliverAsync(original with { Text = "Мульча\nТолько кора.", EditedAt = sentAt.AddMinutes(1) }));

        var kept = await PostAsync(postId);
        Assert.Equal(("Мульча: мой опыт", authors), (kept.Title, kept.Body));
        await using var check = _host.Services.CreateAsyncScope();
        var sync = await check.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramPostSyncs.AsNoTracking()
            .SingleAsync(s => s.PostId == postId, Ct);
        Assert.True(sync.HasOffer);
        Assert.Contains("Только кора.", sync.OfferedBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEditOfAPostStillOnItsWayIsTakenIn()
    {
        await ModeAsync(ChannelRelayMode.Auto);
        var first = Photo(94, "Рассада", "w1") with { AlbumId = "album-wait" };
        await ConsumedAsync(await DeliverAsync(first));
        await ConsumedAsync(await DeliverAsync(first with { Text = "Рассада томатов", EditedAt = DateTimeOffset.UtcNow.AddSeconds(1) }));

        var post = await PostAsync((await SettledAsync(94)).PostId!.Value);
        Assert.Contains("Рассада томатов", post.Body, StringComparison.Ordinal);
    }

    private static TelegramMessageReceived Message(int id, string text, DateTimeOffset sentAt) => new()
    {
        UpdateId = 0,
        ReceivedAt = sentAt,
        Chat = _chat,
        MessageId = id,
        SentAt = sentAt,
        Text = text,
    };

    private static TelegramMessageReceived Photo(int id, string text, string file) =>
        Message(id, text, DateTimeOffset.UtcNow) with
        {
            AlbumId = "album-relay",
            Media = new TelegramMedia("photo", "file-" + file, "unique-" + file) { Size = _picture.Length, Width = 1, Height = 1 },
        };

    private async Task ModeAsync(ChannelRelayMode mode)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        var channel = await blogs.Channels.SingleAsync(c => c.Channel == _channel, Ct);
        channel.ChangeRelayMode(mode);
        await blogs.SaveChangesAsync(Ct);
    }

    private async Task<Guid> DeliverAsync(TelegramMessageReceived message)
    {
        var id = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(
            message with { UpdateId = Interlocked.Increment(ref _update) }, context => context.MessageId = id, Ct);
        return id;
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

    private async Task<Post> PostAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.AsNoTracking().SingleAsync(p => p.Id == id, Ct);
    }

    // Waits until the post of the message is made or left out.
    private async Task<TelegramRelay> SettledAsync(int message)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var relay = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramRelays.AsNoTracking()
                    .SingleOrDefaultAsync(r => r.Channel == _channel && r.Message == message, Ct);
                if (relay is { Status: not (TelegramRelayStatus.Collecting or TelegramRelayStatus.Copying) })
                {
                    return relay;
                }
            }

            await Task.Delay(100, deadline.Token);
        }
    }

    // Answers the file copies as the gateway would, each once the core has saved it.
    private async Task PumpAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                while (_gateway.Copies.TryDequeue(out var copy))
                {
                    await AnswerWhenSavedAsync(copy);
                }

                await Task.Delay(50, _stop.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task AnswerWhenSavedAsync(CopyTelegramFile copy)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<MediaDbContext>().TelegramCopies
                    .AnyAsync(c => c.RequestId == copy.CopyId, _stop.Token))
                {
                    break;
                }
            }

            await Task.Delay(50, deadline.Token);
        }

        await _host.Services.GetRequiredService<InMemoryObjectStorage>().AcceptAsync(copy.UploadUrl, _picture, _stop.Token);
        await _host.Services.GetRequiredService<IBus>().Publish(new TelegramFileCopied(copy.CopyId, _picture.Length), _stop.Token);
    }

    // The gateway of the test: it notes the file copies; the pump answers them.
    private sealed class PlayedGateway : ITelegramGateway
    {
        public ConcurrentQueue<CopyTelegramFile> Copies { get; } = new();

        public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) => Task.CompletedTask;

        public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default)
        {
            Copies.Enqueue(command);
            return Task.CompletedTask;
        }

        public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default) => Task.CompletedTask;

        public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default) => Task.CompletedTask;
    }
}
