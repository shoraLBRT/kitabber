using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments;
using Platform.Modules.Media;
using Platform.Modules.Media.Storage;
using Platform.Modules.Notifications;
using Platform.Modules.Posts;
using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Fake;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// E19-22 (#233): the bridge end to end across the modules, without Telegram. The real workers host (in-memory bus, every
/// module's database) talks to the fake gateway, which plays the recorded scenarios (<c>Fake/Scenarios</c>) and the recorded
/// history (<c>Fake/History</c>) of the one fake channel: the author links the channel by its code (Blogs), carries its
/// history over with the photos (Posts, Media), the new posts are relayed automatically (Posts, Media), by confirmation a
/// post becomes a proposal with its notification (Posts, Notifications), and the discussion group's comments come under
/// the relayed post as guest comments (Comments); carried again with the comments on, the history brings the comments
/// under its past posts from the discussion group with their dates (E19-15). The queue between the gateway and the core is <see cref="BridgeTests"/>.
/// The test runs alone: the spans of its whole core would reach the telemetry the gateway's tests read.
/// </summary>
[Collection(nameof(BridgeFlowTests))]
public sealed class BridgeFlowTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly string _channel = TelegramScenario.ChannelId.ToString(CultureInfo.InvariantCulture);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private readonly Guid _author = Guid.CreateVersion7();
    private readonly CancellationTokenSource _stop = new();
    private IHost _host = null!;
    private FakeTelegramGateway _fake = null!;
    private SavedFirstGateway _gateway = null!;
    private Guid _blog;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateMigratedDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Mail:Provider", "InMemory", $"--{PostsSettings.TelegramImportSweepSecondsKey}", "1",
                $"--ConnectionStrings:Platform={database}"]);
        builder.Services.AddSingleton(provider => new FakeTelegramGateway(provider.GetRequiredService<IBus>(), TimeProvider.System));
        builder.Services.AddSingleton(provider => new SavedFirstGateway(
            provider.GetRequiredService<FakeTelegramGateway>(), provider.GetRequiredService<IServiceScopeFactory>(), _stop.Token));
        builder.Services.AddSingleton<ITelegramGateway>(provider => provider.GetRequiredService<SavedFirstGateway>());
        _host = builder.Build();
        _fake = _host.Services.GetRequiredService<FakeTelegramGateway>();
        _gateway = _host.Services.GetRequiredService<SavedFirstGateway>();
        var storage = _host.Services.GetRequiredService<InMemoryObjectStorage>();
        _fake.Upload = storage.AcceptAsync;
        // The bot sees the recorded history of the fake channel, as the gateway's FakeHistorySource gives it.
        _fake.ChannelHistory[TelegramScenario.ChannelId] =
            [.. TelegramScenario.LoadHistory("history").Events(DateTimeOffset.UtcNow).Select(e => e.Message).OfType<TelegramMessageReceived>()];

        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
                var blog = Subsite.CreatePersonal(_author, DateTimeOffset.UtcNow);
                blogs.Subsites.Add(blog);
                await blogs.SaveChangesAsync(Ct);
                _blog = blog.Id;
            }

            await _host.StartAsync(Ct);
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _gateway.DrainAsync();
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
        _stop.Dispose();
    }

    [Fact]
    public async Task ALinkedChannelLivesOnThePlatformThroughTheFakeGateway()
    {
        // 1. The owner makes the bot an administrator and links the channel by the code posted there.
        await _fake.PlayAsync("access-granted", Ct);
        await LinkAsync();

        // 2. The history is carried over: the titled post, the album with its copied photos, the poll, the short post; the
        // repost and the post with the code of the link are not.
        var import = await StartImportAsync();
        await EventuallyAsync(
            async s => await s.GetRequiredService<PostsDbContext>().TelegramImports.AsNoTracking().SingleAsync(i => i.Id == import, Ct),
            i => i.Status == TelegramImportStatus.Finished,
            "the import of the history finishes");
        var imported = await PostsAsync();
        Assert.Equal(["101", "102", "106", "107"], imported.Select(p => p.SourceMessage).Order(StringComparer.Ordinal));
        Assert.All(imported, p => Assert.Equal((PostStatus.Published, _author, _blog), (p.Status, p.AuthorAccountId, p.BlogId)));
        Assert.Equal("https://t.me/sadovnik_fixture/101", imported.Single(p => p.SourceMessage == "101").SourceUrl);
        AssertGallery(imported.Single(p => p.SourceMessage == "102"), photos: 2);
        // The author keeps the guest comments off (ADR-0245): the import does not even ask for them.
        Assert.Empty(_fake.CommentRequests);

        // 3. The author turns the relay to «автоматически» and the guest comments on: the album of the channel is published
        // with its copied photos; the photo under a spoiler is left in Telegram with a note.
        await ChangeChannelAsync(c =>
        {
            c.ChangeRelayMode(ChannelRelayMode.Auto);
            c.ChangeGuestComments(true);
        });
        await _fake.PlayAsync("album", Ct);
        var album = await RelayedAsync(120, TelegramRelayStatus.Published);
        var albumPost = await PostAsync(album.PostId!.Value);
        Assert.Equal((PostStatus.Published, "120"), (albumPost.Status, albumPost.SourceMessage));
        AssertGallery(albumPost, photos: 2);
        Assert.Contains("Не перенесено: фото под спойлером", albumPost.Body, StringComparison.Ordinal);

        // 4. By confirmation a new post is the author's draft, proposed with a notification; its edits change nothing.
        await ChangeChannelAsync(c => c.ChangeRelayMode(ChannelRelayMode.Confirm));
        await _fake.PlayAsync("edit", Ct);
        var proposed = await RelayedAsync(110, TelegramRelayStatus.Proposed);
        var draft = await PostAsync(proposed.PostId!.Value);
        Assert.Equal((PostStatus.Draft, _author, "110"), (draft.Status, draft.AuthorAccountId, draft.SourceMessage));
        var notification = await EventuallyAsync(
            async s => await s.GetRequiredService<NotificationsDbContext>().Notifications.AsNoTracking()
                .SingleOrDefaultAsync(n => n.Type == NotificationType.TelegramPostProposal, Ct),
            n => n is not null,
            "the author is notified of the proposal");
        Assert.Equal((_author, (Guid?)draft.Id, (Guid?)_blog), (notification!.RecipientAccountId, notification.PostId, notification.BlogId));

        // 5. Automatically again: the post of the discussion's scenario is published and the readers' comments come under
        // it as guest comments, the reply under its comment, the edit with its new text; the bot and the join do not.
        await ChangeChannelAsync(c => c.ChangeRelayMode(ChannelRelayMode.Auto));
        await _fake.PlayAsync("comments", Ct);
        var discussed = await RelayedAsync(140, TelegramRelayStatus.Published);
        var comments = await EventuallyAsync(
            async s => await s.GetRequiredService<CommentsDbContext>().Comments.AsNoTracking()
                .Where(c => c.PostId == discussed.PostId).OrderBy(c => c.Depth).ToListAsync(Ct),
            c => c.Count == 2 && c.Any(x => x.Text == "А осенью чем?"),
            "the guest comments come under the relayed post");
        Assert.All(comments, c => Assert.Equal(CommentKind.Guest, c.Kind));
        Assert.Equal(["202", "203"], comments.Select(c => c.SourceMessage));
        Assert.Equal(("Читатель", "https://t.me/chitatel_fixture"), (comments[0].GuestName, comments[0].GuestUrl));
        Assert.Equal(comments[0].Id, comments[1].ParentId);

        // Nothing else became a post: the history, the album, the proposal and the discussed post.
        Assert.Equal(7, (await PostsAsync()).Count);

        // 6. With the comments on, the history is carried again (E19-15, ADR-0255): no post is doubled, and the comments
        // under the past posts come from the discussion group with their own dates, the reply under its comment.
        _fake.GroupHistory[TelegramScenario.ChannelId] =
            [.. TelegramScenario.LoadHistory("comments").Events(DateTimeOffset.UtcNow).Select(e => e.Message).OfType<TelegramMessageReceived>()];
        var again = await StartImportAsync();
        await EventuallyAsync(
            async s => await s.GetRequiredService<PostsDbContext>().TelegramImports.AsNoTracking().SingleAsync(i => i.Id == again, Ct),
            i => i.Status == TelegramImportStatus.Finished,
            "the second import finishes");
        Assert.Equal(7, (await PostsAsync()).Count);
        var titled = imported.Single(p => p.SourceMessage == "101").Id;
        var past = await EventuallyAsync(
            async s => await s.GetRequiredService<CommentsDbContext>().Comments.AsNoTracking()
                .Where(c => c.PostId == titled).OrderBy(c => c.SourceMessage).ToListAsync(Ct),
            c => c.Count == 3,
            "the comments come under the past post");
        Assert.Equal(["302", "303", "304"], past.Select(c => c.SourceMessage));
        Assert.All(past, c => Assert.Equal(CommentKind.Guest, c.Kind));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1735703600), past[0].CreatedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1735707200), past[1].CreatedAt);
        Assert.Equal(("Ольга", "https://t.me/olga_fixture"), (past[0].GuestName, past[0].GuestUrl));
        Assert.Equal((past[0].Id, 2), (past[1].ParentId, past[1].Depth));
        Assert.Null(past[2].ParentId);
        var shortPost = imported.Single(p => p.SourceMessage == "107").Id;
        await EventuallyAsync(
            async s => await s.GetRequiredService<CommentsDbContext>().Comments.AsNoTracking().CountAsync(c => c.PostId == shortPost, Ct),
            count => count == 1,
            "the comment comes under the short past post");
    }

    private async Task LinkAsync()
    {
        ChannelLinkRequest request;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            request = await scope.ServiceProvider.GetRequiredService<ChannelLinks>().RequestAsync(_blog, _author, Ct);
        }

        // The administrator posts the code in the channel: a post of the recorded channel with the code for its text.
        var post = TelegramScenario.Load("new-post").Events(DateTimeOffset.UtcNow).Select(e => e.Message)
            .OfType<TelegramMessageReceived>().First() with
        {
            UpdateId = 900,
            MessageId = 99,
            Text = request.Code,
            Entities = [],
        };
        await _host.Services.GetRequiredService<IBus>().Publish(post, Ct);
        await EventuallyAsync(
            async s => await s.GetRequiredService<BlogsDbContext>().ChannelLinkRequests.AsNoTracking()
                .SingleAsync(r => r.SubsiteId == _blog, Ct),
            r => r.Channel == _channel,
            "the code is seen in the channel");

        await using var confirm = _host.Services.CreateAsyncScope();
        var (outcome, channel) = await confirm.ServiceProvider.GetRequiredService<ChannelLinks>().ConfirmAsync(_blog, Ct);
        Assert.Equal(ChannelLinkOutcome.Linked, outcome);
        Assert.Equal((_channel, "https://t.me/sadovnik_fixture"), (channel!.Channel, channel.Url));
    }

    private async Task<Guid> StartImportAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var import = TelegramImport.Start(_author, _blog, _channel, TelegramImportChoices.Default, DateTimeOffset.UtcNow);
        db.TelegramImports.Add(import);
        await db.SaveChangesAsync(Ct);
        return import.Id;
    }

    private async Task ChangeChannelAsync(Action<BlogChannel> change)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        change(await db.Channels.SingleAsync(c => c.Channel == _channel, Ct));
        await db.SaveChangesAsync(Ct);
    }

    private async Task<TelegramRelay> RelayedAsync(int message, TelegramRelayStatus status) =>
        (await EventuallyAsync(
            async s => await s.GetRequiredService<PostsDbContext>().TelegramRelays.AsNoTracking()
                .SingleOrDefaultAsync(r => r.Channel == _channel && r.Message == message, Ct),
            r => r?.Status == status,
            $"the channel's post {message} is {status}"))!;

    private async Task<List<Post>> PostsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.AsNoTracking()
            .Where(p => p.SourceChannel == _channel).ToListAsync(Ct);
    }

    private async Task<Post> PostAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.AsNoTracking().SingleAsync(p => p.Id == id, Ct);
    }

    private static void AssertGallery(Post post, int photos)
    {
        var gallery = JsonDocument.Parse(post.Body).RootElement.GetProperty("blocks")[0];
        Assert.Equal("gallery", gallery.GetProperty("type").GetString());
        Assert.Equal(photos, gallery.GetProperty("data").GetProperty("items").GetArrayLength());
    }

    private async Task<T> EventuallyAsync<T>(Func<IServiceProvider, Task<T>> read, Func<T, bool> done, string what)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var value = await read(scope.ServiceProvider);
                if (done(value))
                {
                    return value;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"Not within {_timeout}: {what}.");
            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        }
    }

    /// <summary>
    /// The fake gateway behind a wait: a command is answered once the core has saved what names it — the request of the
    /// import, the copy of the file. Over the real queue the command leaves with that save (the outbox), so an answer never
    /// comes first; the fake answers at once, so without the wait it could (#223).
    /// </summary>
    private sealed class SavedFirstGateway(FakeTelegramGateway fake, IServiceScopeFactory scopes, CancellationToken stop)
        : ITelegramGateway
    {
        private readonly ConcurrentBag<Task> _answers = [];

        public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) => fake.RequestStatusAsync(requestId, ct);

        public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default) =>
            Later(
                db => db.GetRequiredService<PostsDbContext>().TelegramImports.AnyAsync(i => i.RequestId == command.RequestId, stop),
                () => fake.ReadHistoryAsync(command, stop));

        // An announcement is sent once it is saved (ADR-0257): the request names it.
        public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default) =>
            Later(
                db => db.GetRequiredService<PostsDbContext>().TelegramAnnouncements.AnyAsync(a => a.Id == command.RequestId, stop),
                () => fake.AnnounceAsync(command, stop));

        // The comments of an import are asked for once its page is saved (ADR-0255): the request names the import.
        public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default) =>
            Later(
                db => db.GetRequiredService<PostsDbContext>().TelegramImports.AnyAsync(i => i.Id == command.RequestId, stop),
                () => fake.ReadCommentsAsync(command, stop));

        public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default) =>
            Later(
                db => db.GetRequiredService<MediaDbContext>().TelegramCopies.AnyAsync(c => c.RequestId == command.CopyId, stop),
                () => fake.CopyFileAsync(command, stop));

        public async Task DrainAsync()
        {
            try
            {
                await Task.WhenAll(_answers);
            }
            catch (OperationCanceledException)
            {
                // The test is over.
            }
        }

        private Task Later(Func<IServiceProvider, Task<bool>> saved, Func<Task> answer)
        {
            _answers.Add(Task.Run(
                async () =>
                {
                    var deadline = DateTime.UtcNow + _timeout;
                    while (DateTime.UtcNow < deadline)
                    {
                        await using (var scope = scopes.CreateAsyncScope())
                        {
                            if (await saved(scope.ServiceProvider))
                            {
                                await answer();
                                return;
                            }
                        }

                        await Task.Delay(50, stop);
                    }
                },
                CancellationToken.None));
            return Task.CompletedTask;
        }
    }
}

/// <summary>Runs <see cref="BridgeFlowTests"/> after the others, not beside them.</summary>
[CollectionDefinition(nameof(BridgeFlowTests), DisableParallelization = true)]
public sealed class BridgeFlowRunsAlone;
