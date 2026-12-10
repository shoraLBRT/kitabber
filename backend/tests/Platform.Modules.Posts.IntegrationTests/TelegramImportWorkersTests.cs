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
/// E19-07 (FR-TG-2, ADR-0241): the real workers host (in-memory bus and storage) carries a linked channel's history into
/// the blog in the background. The test plays the gateway: it answers each history and file command once the core has
/// saved it, as the queue would deliver it. The posts keep their original dates, an album keeps its copied photos,
/// reposts and the code of the link are left out, a lost request is sent again, a second run makes no doubles, and an
/// unlinked channel stops the import. E19-17 (#232): a carried-over post passes the filters of the platform — a
/// rejected one is not carried, one held goes to the moderators' queue — but repeats in an archive are no spam. E19-15
/// (ADR-0255): the comments under the carried posts are asked for when the channel takes guest comments and the import
/// was not told to leave them; a gateway that cannot read them is noted in the report, and the posts go on.
/// </summary>
public sealed class TelegramImportWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const long _channelId = -1001000000077;
    private static readonly string _channel = _channelId.ToString(CultureInfo.InvariantCulture);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);
    private static readonly DateTimeOffset _start = new(2024, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TelegramChat _chat = new(_channelId, TelegramChatKind.Channel, "Записки садовника", "sadovnik_test");

    private static readonly byte[] _picture = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly PlayedGateway _gateway = new();
    private readonly Guid _author = Guid.CreateVersion7();
    private readonly CancellationTokenSource _stop = new();
    private IHost _host = null!;
    private Guid _blog;
    private Task _pump = Task.CompletedTask;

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
                blogs.Channels.Add(BlogChannel.Link(blog.Id, _channel, new Uri("https://t.me/sadovnik_test"), DateTimeOffset.UtcNow));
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
    public async Task TheHistoryIsCarriedOverWithItsDatesAndAReport()
    {
        _gateway.History.AddRange(History());

        var import = await StartAsync();
        await FinishedAsync(import);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var posts = await db.Posts.AsNoTracking().Where(p => p.SourceChannel == _channel).ToListAsync(Ct);
        // A titled post, an album of two photos, a poll and 60 short posts; the repost and the code of the link are left out.
        Assert.Equal(63, posts.Count);
        Assert.All(posts, p => Assert.Equal((PostStatus.Published, _author, _blog), (p.Status, p.AuthorAccountId, p.BlogId)));
        Assert.All(posts, p => Assert.Equal(p.SourcePublishedAt, p.PublishedAt));
        var titled = Assert.Single(posts, p => p.SourceMessage == "10");
        Assert.Equal("Весенняя обрезка", titled.Title);
        Assert.Equal(_start, titled.PublishedAt);
        Assert.Equal("https://t.me/sadovnik_test/10", titled.SourceUrl);
        var album = Assert.Single(posts, p => p.SourceMessage == "11");
        var gallery = JsonDocument.Parse(album.Body).RootElement.GetProperty("blocks")[0];
        Assert.Equal("gallery", gallery.GetProperty("type").GetString());
        Assert.Equal(2, gallery.GetProperty("data").GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(posts, p => p.SourceMessage is "12" or "13" or "14");
        var poll = Assert.Single(posts, p => p.SourceMessage == "15");
        Assert.Contains("\"poll\"", poll.Body, StringComparison.Ordinal);

        var report = await ReportAsync(import);
        Assert.Equal((63, 2, 0), (report.Imported, report.Skipped, report.Failed));
        Assert.Equal(
            [(13, TelegramImportReason.Repost), (14, TelegramImportReason.LinkCode)],
            report.Items.Where(i => i.Outcome == TelegramImportOutcome.Skipped).OrderBy(i => i.Message)
                .Select(i => (i.Message, i.Reason!.Value)));
        Assert.Equal(100, report.Import.Progress);
        Assert.True(_gateway.HistoryRequests.Count >= 2, "66 messages take two pages");
    }

    [Fact]
    public async Task TheChoicesOfTheAuthorDecideThePeriodTheFilesAndTheReposts()
    {
        // #660 (ADR-0247): from the album on, without the files, with the reposts.
        _gateway.History.AddRange(History());

        var import = await StartAsync(new TelegramImportChoices(_start.AddHours(1), CopyMedia: false, IncludeReposts: true));
        await FinishedAsync(import);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var posts = await db.Posts.AsNoTracking().Where(p => p.SourceChannel == _channel).ToListAsync(Ct);
        // The album, the repost, the poll and 60 short posts; the post before the period is not even noted.
        Assert.Equal(63, posts.Count);
        Assert.DoesNotContain(posts, p => p.SourceMessage == "10");
        Assert.Contains(posts, p => p.SourceMessage == "13");
        var album = Assert.Single(posts, p => p.SourceMessage == "11");
        Assert.DoesNotContain("\"gallery\"", album.Body, StringComparison.Ordinal);
        Assert.Contains("Не перенесено", album.Body, StringComparison.Ordinal);
        Assert.Equal(0, _gateway.FileCopies);

        var report = await ReportAsync(import);
        Assert.Equal((63, 1, 0), (report.Imported, report.Skipped, report.Failed));
        Assert.DoesNotContain(report.Items, i => i.Message == 10);
        Assert.Equal(100, report.Import.Progress);
    }

    [Fact]
    public async Task ALostRequestIsSentAgainAndASecondRunMakesNoDoubles()
    {
        _gateway.History.AddRange(History());
        _gateway.DropNextHistoryRequest = true;

        var import = await StartAsync();
        var lost = await RequestSavedAsync(import);
        // The answer was lost: once the request is old enough, the pass of the workers sends it again.
        await AgeRequestAsync(import);
        await FinishedAsync(import);
        // The lost answer coming late changes nothing.
        await _host.Services.GetRequiredService<IBus>().Publish(_gateway.Answer(lost), Ct);

        var second = await StartAsync();
        Assert.NotEqual(import, second);
        await FinishedAsync(second);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        Assert.Equal(63, await db.Posts.CountAsync(p => p.SourceChannel == _channel, Ct));
        Assert.Equal((63, 2, 0), await CountsAsync(import));
        Assert.Equal((0, 65, 0), await CountsAsync(second));
    }

    // E19-10, ADR-0243: a proposal the author skipped does not come back with the history import either; its draft is
    // deleted, so only the relay's row remembers it.
    [Fact]
    public async Task ThePostsPassTheFiltersOfThePlatformAndAHeldOneWaitsForAModerator()
    {
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var lists = scope.ServiceProvider.GetRequiredService<AntispamLists>();
            await lists.AddAsync(SpamLists.StopWord, "казино", Guid.CreateVersion7(), Ct);
            await lists.AddAsync(SpamLists.SpamDomain, "spam-garden.ru", Guid.CreateVersion7(), Ct);
        }

        const string repeated = "Напоминаю: полив по вечерам, а не в жару днём.";
        _gateway.History.AddRange(
        [
            Message(20, "Лучшее казино для садоводов."),
            Message(21, "Семена со скидкой: spam-garden.ru/sale"),
            Message(22, "Бл@ть, опять заморозки."),
            Message(23, repeated),
            Message(24, repeated),
        ]);

        var import = await StartAsync();
        await FinishedAsync(import);

        await using var read = _host.Services.CreateAsyncScope();
        var posts = await read.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.AsNoTracking()
            .Where(p => p.SourceChannel == _channel).ToListAsync(Ct);
        // The spam link and the vulgar word are not carried; an archive may say the same twice.
        Assert.Equal(["20", "23", "24"], posts.Select(p => p.SourceMessage).Order(StringComparer.Ordinal));
        Assert.All(posts, p => Assert.Equal(PostStatus.Published, p.Status));
        var report = await ReportAsync(import);
        Assert.Equal((3, 0, 2), (report.Imported, report.Skipped, report.Failed));
        Assert.All(
            report.Items.Where(i => i.Outcome == TelegramImportOutcome.Failed),
            i => Assert.Equal(TelegramImportReason.Rejected, i.Reason));

        // The post with the stop word waits hidden for a moderator, the others do not.
        var held = Assert.Single(await read.ServiceProvider.GetRequiredService<ModerationDbContext>().ReviewItems.AsNoTracking()
            .ToListAsync(Ct));
        Assert.Equal(posts.Single(p => p.SourceMessage == "20").Id, held.ContentId);
        Assert.True(held.Held);
    }

    [Fact]
    public async Task AProposalTheAuthorSkippedIsNotImported()
    {
        _gateway.History.AddRange([Message(20, "Пропущенная заметка."), Message(21, "Новая заметка.")]);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var now = DateTimeOffset.UtcNow;
            var relay = TelegramRelay.Receive(
                _channel, new ChannelRelay(_blog, _author, ChannelRelayMode.Confirm), Message(20, "Пропущенная заметка."), now);
            relay.Proposed(Guid.CreateVersion7(now), null, now);
            relay.Declined(now);
            db.TelegramRelays.Add(relay);
            await db.SaveChangesAsync(Ct);
        }

        var import = await StartAsync();
        await FinishedAsync(import);

        await using var read = _host.Services.CreateAsyncScope();
        Assert.Equal(
            ["21"],
            await read.ServiceProvider.GetRequiredService<PostsDbContext>().Posts
                .Where(p => p.SourceChannel == _channel).Select(p => p.SourceMessage).ToListAsync(Ct));
        Assert.Equal((1, 1, 0), await CountsAsync(import));
    }

    [Fact]
    public async Task AnImportStopsWhenTheChannelIsUnlinkedOrTheHistoryCannotBeRead()
    {
        _gateway.History.AddRange(History());
        _gateway.Failure = TelegramHistoryFailure.Unavailable;

        var import = await StartAsync();
        var stopped = await StoppedAsync(import);
        Assert.Equal(TelegramImportStopReason.Unavailable, stopped.StopReason);

        // Started again, it goes on; the channel unlinked meanwhile stops it before a page is carried over.
        _gateway.Failure = null;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            await blogs.Channels.Where(c => c.Channel == _channel).ExecuteDeleteAsync(Ct);
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var row = await db.TelegramImports.SingleAsync(i => i.Id == import, Ct);
            row.Resume(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(Ct);
        }

        stopped = await StoppedAsync(import);
        Assert.Equal(TelegramImportStopReason.Unlinked, stopped.StopReason);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.AnyAsync(Ct));
        }
    }

    [Fact]
    public async Task TheCommentsOfTheCarriedPostsAreAskedForWhenTheChannelTakesThem()
    {
        _gateway.History.AddRange([Message(30, "Первый пост."), Message(31, "Второй пост.")]);
        await TakeGuestCommentsAsync();

        var import = await StartAsync();
        await FinishedAsync(import);

        var asked = _gateway.CommentRequests.OrderBy(r => r.MessageId).ToList();
        Assert.Equal([30, 31], asked.Select(r => r.MessageId));
        Assert.All(asked, r => Assert.Equal(
            (import, _channelId, (int?)null, TelegramImportRules.CommentsPageSize), (r.RequestId, r.ChannelId, r.AfterMessageId, r.Limit)));

        // Carried again, the posts are already there — their comments are asked for once more, to bring back those the
        // relay could not take; a comment already carried is not doubled by the Comments module.
        var again = await StartAsync();
        await FinishedAsync(again);
        Assert.Equal([30, 31], _gateway.CommentRequests.Where(r => r.RequestId == again).Select(r => r.MessageId).Order());
    }

    [Fact]
    public async Task TheCommentsAreNotAskedForWhenTheImportOrTheChannelLeavesThem()
    {
        _gateway.History.AddRange([Message(30, "Первый пост.")]);

        // The channel keeps the guest comments off (ADR-0245): nothing is asked, whatever the import chose.
        await FinishedAsync(await StartAsync());
        Assert.Empty(_gateway.CommentRequests);

        // The channel takes them, but the author chose the posts only.
        await TakeGuestCommentsAsync();
        var import = await StartAsync(TelegramImportChoices.Default with { ImportComments = false });
        await FinishedAsync(import);
        Assert.Empty(_gateway.CommentRequests);
        Assert.False((await ReportAsync(import)).Import.ImportComments);
    }

    [Fact]
    public async Task AGatewayThatCannotReadCommentsIsNotedAndThePostsGoOn()
    {
        _gateway.History.AddRange([Message(30, "Первый пост."), Message(31, "Второй пост.")]);
        _gateway.CommentsFailure = TelegramHistoryFailure.Unavailable;
        await TakeGuestCommentsAsync();

        var import = await StartAsync();
        await FinishedAsync(import);

        var report = await EventuallyAsync(import, i => i.CommentsFailure is not null);
        Assert.Equal((TelegramHistoryFailure.Unavailable, TelegramImportStatus.Finished), (report.CommentsFailure, report.Status));
        Assert.Equal((2, 0, 0), await CountsAsync(import));
    }

    private async Task TakeGuestCommentsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        var channel = await blogs.Channels.SingleAsync(c => c.Channel == _channel, Ct);
        channel.ChangeGuestComments(true);
        await blogs.SaveChangesAsync(Ct);
    }

    private static List<TelegramMessageReceived> History()
    {
        var messages = new List<TelegramMessageReceived>
        {
            Message(10, "Весенняя обрезка\nРежем на почку, которая смотрит наружу.") with
            {
                Entities = [new TelegramTextEntity("bold", 0, 16)],
            },
            Message(11, "Первые тюльпаны") with
            {
                AlbumId = "album-1", Media = new TelegramMedia("photo", "file-p1", "unique-p1") { Size = _picture.Length, Width = 1, Height = 1 },
            },
            Message(12, string.Empty) with
            {
                AlbumId = "album-1", Media = new TelegramMedia("photo", "file-p2", "unique-p2") { Size = _picture.Length, Width = 1, Height = 1 },
            },
            Message(13, "Репост") with { Forward = new TelegramForward(-1001999999999, 7, Automatic: false) },
            Message(14, "K7QD-3MZP-WX4H"),
            Message(15, string.Empty) with { Poll = new TelegramPoll("Что сажаем?", ["Чеснок", "Лук"], true, false) },
        };
        messages.AddRange(Enumerable.Range(20, 60).Select(n => Message(n, $"Заметка номер {n}.")));
        return messages;
    }

    private static TelegramMessageReceived Message(int id, string text) => new()
    {
        UpdateId = 0,
        ReceivedAt = _start,
        Chat = _chat,
        MessageId = id,
        SentAt = _start.AddHours(id - 10),
        Text = text,
    };

    private async Task<Guid> StartAsync(TelegramImportChoices? choices = null)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var import = TelegramImport.Start(_author, _blog, _channel, choices ?? TelegramImportChoices.Default, DateTimeOffset.UtcNow);
        db.TelegramImports.Add(import);
        await db.SaveChangesAsync(Ct);
        return import.Id;
    }

    private async Task<TelegramImport> FinishedAsync(Guid id) =>
        await EventuallyAsync(id, i => i.Status == TelegramImportStatus.Finished);

    private async Task<TelegramImport> StoppedAsync(Guid id) =>
        await EventuallyAsync(id, i => i.Status == TelegramImportStatus.Stopped);

    private async Task<ReadTelegramHistory> RequestSavedAsync(Guid id)
    {
        var import = await EventuallyAsync(id, i => i.RequestId is not null);
        return new ReadTelegramHistory(import.RequestId!.Value, _channelId, null, TelegramImportRules.PageSize);
    }

    private async Task AgeRequestAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var old = DateTimeOffset.UtcNow - TelegramImportRules.RequestTimeout - TimeSpan.FromMinutes(1);
        await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImports
            .Where(i => i.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.RequestedAt, old), Ct);
    }

    private async Task<TelegramImport> EventuallyAsync(Guid id, Func<TelegramImport, bool> condition)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var import = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImports.AsNoTracking()
                    .SingleAsync(i => i.Id == id, Ct);
                if (condition(import))
                {
                    return import;
                }
            }

            await Task.Delay(100, deadline.Token);
        }
    }

    private async Task<(int Imported, int Skipped, int Failed)> CountsAsync(Guid id)
    {
        var report = await ReportAsync(id);
        return (report.Imported, report.Skipped, report.Failed);
    }

    private async Task<(TelegramImport Import, List<TelegramImportItem> Items, int Imported, int Skipped, int Failed)> ReportAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var import = await db.TelegramImports.AsNoTracking().SingleAsync(i => i.Id == id, Ct);
        var items = await db.TelegramImportItems.AsNoTracking().Where(i => i.ImportId == id).ToListAsync(Ct);
        return (import, items, Count(TelegramImportOutcome.Imported), Count(TelegramImportOutcome.Skipped),
            Count(TelegramImportOutcome.Failed));

        int Count(TelegramImportOutcome outcome) => items.Count(i => i.Outcome == outcome);
    }

    // Answers the commands as the gateway would, each once the core has saved what names it: the request of the import,
    // the copy of the file. An answer that came first would find nothing, as it could not over the real queue.
    private async Task PumpAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                while (_gateway.Commands.TryDequeue(out var command))
                {
                    await AnswerWhenSavedAsync(command);
                }

                await Task.Delay(50, _stop.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task AnswerWhenSavedAsync(object command)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await SavedAsync(command))
        {
            await Task.Delay(50, deadline.Token);
        }

        var bus = _host.Services.GetRequiredService<IBus>();
        switch (command)
        {
            case ReadTelegramHistory read:
                await bus.Publish(_gateway.Answer(read), _stop.Token);
                break;
            case ReadTelegramComments comments:
                await bus.Publish(
                    new TelegramCommentsNotRead(comments.RequestId, comments.ChannelId, comments.MessageId, _gateway.CommentsFailure!.Value),
                    _stop.Token);
                break;
            case CopyTelegramFile copy:
                await _host.Services.GetRequiredService<InMemoryObjectStorage>().AcceptAsync(copy.UploadUrl, _picture, _stop.Token);
                await bus.Publish(new TelegramFileCopied(copy.CopyId, _picture.Length), _stop.Token);
                break;
        }
    }

    private async Task<bool> SavedAsync(object command)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return command switch
        {
            ReadTelegramHistory read => await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImports
                .AnyAsync(i => i.RequestId == read.RequestId, _stop.Token),
            ReadTelegramComments comments => await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImports
                .AnyAsync(i => i.Id == comments.RequestId, _stop.Token),
            CopyTelegramFile copy => await scope.ServiceProvider.GetRequiredService<MediaDbContext>().TelegramCopies
                .AnyAsync(c => c.RequestId == copy.CopyId, _stop.Token),
            _ => true,
        };
    }

    // The gateway of the test: it notes the commands; the pump answers them.
    private sealed class PlayedGateway : ITelegramGateway
    {
        public List<TelegramMessageReceived> History { get; } = [];

        public ConcurrentQueue<object> Commands { get; } = new();

        public ConcurrentBag<ReadTelegramHistory> HistoryRequests { get; } = [];

        public TelegramHistoryFailure? Failure { get; set; }

        public ConcurrentBag<ReadTelegramComments> CommentRequests { get; } = [];

        /// <summary>When set, the comment requests are answered with it; otherwise they are only noted.</summary>
        public TelegramHistoryFailure? CommentsFailure { get; set; }

        public bool DropNextHistoryRequest { get; set; }

        public int FileCopies => _fileCopies;

        public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) => Task.CompletedTask;

        private int _fileCopies;

        public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _fileCopies);
            Commands.Enqueue(command);
            return Task.CompletedTask;
        }

        public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default)
        {
            HistoryRequests.Add(command);
            if (DropNextHistoryRequest)
            {
                DropNextHistoryRequest = false;
            }
            else
            {
                Commands.Enqueue(command);
            }

            return Task.CompletedTask;
        }

        public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default)
        {
            CommentRequests.Add(command);
            if (CommentsFailure is not null)
            {
                Commands.Enqueue(command);
            }

            return Task.CompletedTask;
        }

        public object Answer(ReadTelegramHistory command)
        {
            if (Failure is { } failure)
            {
                return new TelegramHistoryNotRead(command.RequestId, command.ChannelId, failure);
            }

            var older = History.Where(m => command.BeforeMessageId is not { } before || m.MessageId < before)
                .OrderByDescending(m => m.MessageId).ToList();
            var page = older.Take(command.Limit).ToList();
            return new TelegramHistoryRead(
                command.RequestId, command.ChannelId, page, older.Count > page.Count ? page[^1].MessageId : null);
        }
    }
}
