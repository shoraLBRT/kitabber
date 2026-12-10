using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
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
/// E19-08 (FR-TG-2, ADR-0253): the fallback import from a Telegram Desktop export, on the real workers host (in-memory
/// bus and storage) with a gateway that must never be asked. The export goes through the same converter and the same
/// import as the history the gateway reads: the posts keep their dates, a guessed album keeps its photos, a repost is
/// left out, and an upload of the same export again makes no doubles. The archive is untrusted: a path out of the export
/// is never opened, and an archive past its limits, of another channel or not an export at all starts nothing.
/// </summary>
public sealed class TelegramArchiveImportTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const long _bareId = 1000000079;
    private const long _channelId = -1001000000079;
    private static readonly string _channel = _channelId.ToString(CultureInfo.InvariantCulture);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);
    private static readonly DateTimeOffset _start = new(2024, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly CountingGateway _gateway = new();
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
                blogs.Channels.Add(BlogChannel.Link(blog.Id, _channel, null, DateTimeOffset.UtcNow));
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
    public async Task AnExportIsCarriedOverWithoutTelegramAndARepeatMakesNoDoubles()
    {
        var archive = Export();

        var first = await StartAsync(archive);
        Assert.Null(first.Problem);
        var import = await FinishedAsync(first.Import!.Id);
        Assert.Equal(TelegramImportSource.Archive, import.Source);

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var posts = await db.Posts.AsNoTracking().Where(p => p.SourceChannel == _channel).ToListAsync(Ct);
            // The titled post, the album, the post whose file path climbs out of the export, the poll; not the repost.
            Assert.Equal(["10", "11", "14", "15"], posts.Select(p => p.SourceMessage).Order(StringComparer.Ordinal));
            Assert.All(posts, p => Assert.Equal((PostStatus.Published, _author, _blog), (p.Status, p.AuthorAccountId, p.BlogId)));
            var titled = Assert.Single(posts, p => p.SourceMessage == "10");
            Assert.Equal(_start, titled.PublishedAt);
            Assert.Equal("Весенняя обрезка", titled.Title);
            Assert.Contains("наружу", titled.Body, StringComparison.Ordinal);
            var album = Assert.Single(posts, p => p.SourceMessage == "11");
            var gallery = JsonDocument.Parse(album.Body).RootElement.GetProperty("blocks")[0];
            Assert.Equal("gallery", gallery.GetProperty("type").GetString());
            Assert.Equal(2, gallery.GetProperty("data").GetProperty("items").GetArrayLength());
            Assert.Contains("Через лаз", Assert.Single(posts, p => p.SourceMessage == "14").Body, StringComparison.Ordinal);
            Assert.Contains("\"poll\"", Assert.Single(posts, p => p.SourceMessage == "15").Body, StringComparison.Ordinal);
            // The kept messages of a finished import go.
            Assert.False(await db.TelegramArchiveMessages.AnyAsync(m => m.ImportId == import.Id, Ct));
        }

        var counted = await CountsAsync(import.Id);
        Assert.Equal((4, 1, 0), counted);

        // The same export again: every post is there already, nothing is carried twice.
        var second = await StartAsync(archive);
        var again = await FinishedAsync(second.Import!.Id);
        Assert.Equal((0, 5, 0), await CountsAsync(again.Id));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            Assert.Equal(4, await db.Posts.CountAsync(p => p.SourceChannel == _channel, Ct));
        }

        // Telegram was never asked: no page, no file.
        Assert.Equal(0, _gateway.Calls);
    }

    [Fact]
    public async Task AnArchiveThatIsNotTheLinkedChannelsExportStartsNothing()
    {
        Assert.Equal(TelegramArchiveProblem.Invalid, (await StartAsync("not a zip"u8.ToArray())).Problem);
        Assert.Equal(
            TelegramArchiveProblem.Invalid,
            (await StartAsync(TelegramExportArchive.Zip(new JsonObject(), folder: "deep/er/"))).Problem);
        var broken = TelegramExportArchive.Zip(new JsonObject());
        Assert.Equal(TelegramArchiveProblem.NotChannel, (await StartAsync(broken)).Problem);
        var group = TelegramExportArchive.Channel(_bareId);
        group["type"] = "private_supergroup";
        Assert.Equal(TelegramArchiveProblem.NotChannel, (await StartAsync(TelegramExportArchive.Zip(group))).Problem);
        Assert.Equal(
            TelegramArchiveProblem.WrongChannel,
            (await StartAsync(TelegramExportArchive.Zip(TelegramExportArchive.Channel(1999999999)))).Problem);

        await using var scope = _host.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImports.AnyAsync(Ct));
    }

    [Fact]
    public async Task AnArchivePastItsLimitsStartsNothing()
    {
        var picture = TelegramExportArchive.Message(11, _start);
        picture["photo"] = "photos/big.png";
        // A file that unpacks to more than the archive may hold together: a zip bomb stops at the limit.
        var bomb = TelegramExportArchive.Zip(
            TelegramExportArchive.Channel(_bareId, picture),
            new Dictionary<string, byte[]> { [TelegramExportArchive.Folder + "photos/big.png"] = new byte[200_000] });
        Assert.Equal(
            TelegramArchiveProblem.TooLarge,
            (await StartAsync(bomb, new TelegramArchiveLimits(1L << 20, 1L << 20, 100, 100_000))).Problem);
        // result.json past its limit.
        Assert.Equal(
            TelegramArchiveProblem.TooLarge,
            (await StartAsync(Export(), new TelegramArchiveLimits(1L << 20, 100, 100, 1L << 20))).Problem);
        // Too many entries.
        Assert.Equal(
            TelegramArchiveProblem.TooLarge,
            (await StartAsync(Export(), new TelegramArchiveLimits(1L << 20, 1L << 20, 2, 1L << 20))).Problem);

        await using var scope = _host.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImports.AnyAsync(Ct));
    }

    // A channel's export: a titled post with markup, an album guessed from two photos sent in one second, a repost, a
    // post whose file path climbs out of the export, a poll and the service message of the channel's creation.
    private static byte[] Export()
    {
        var created = new JsonObject
        {
            ["id"] = 1,
            ["type"] = "service",
            ["date_unixtime"] = _start.AddDays(-1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["action"] = "create_channel",
        };
        var titled = TelegramExportArchive.Message(10, _start);
        titled["text_entities"] = new JsonArray(
            new JsonObject { ["type"] = "bold", ["text"] = "Весенняя обрезка" },
            new JsonObject { ["type"] = "plain", ["text"] = "\nРежем на " },
            new JsonObject { ["type"] = "bold", ["text"] = "почку" },
            new JsonObject { ["type"] = "plain", ["text"] = ", которая смотрит наружу." });
        var albumAt = _start.AddHours(1);
        var first = TelegramExportArchive.Message(11, albumAt, "Первые тюльпаны");
        first["photo"] = "photos/photo_1.png";
        first["width"] = 1;
        first["height"] = 1;
        var second = TelegramExportArchive.Message(12, albumAt);
        second["photo"] = "photos/photo_2.png";
        second["width"] = 1;
        second["height"] = 1;
        var repost = TelegramExportArchive.Message(13, _start.AddHours(3), "Репост");
        repost["forwarded_from"] = "Другой канал";
        repost["forwarded_from_id"] = "channel1999999999";
        var climbing = TelegramExportArchive.Message(14, _start.AddHours(4), "Через лаз");
        climbing["file"] = "../outside.png";
        var poll = TelegramExportArchive.Message(15, _start.AddHours(5));
        poll["poll"] = new JsonObject
        {
            ["question"] = "Что сажаем?",
            ["closed"] = false,
            ["answers"] = new JsonArray(new JsonObject { ["text"] = "Чеснок" }, new JsonObject { ["text"] = "Лук" }),
        };
        return TelegramExportArchive.Zip(
            TelegramExportArchive.Channel(_bareId, created, titled, first, second, repost, climbing, poll),
            new Dictionary<string, byte[]>
            {
                [TelegramExportArchive.Folder + "photos/photo_1.png"] = TelegramExportArchive.Picture,
                [TelegramExportArchive.Folder + "photos/photo_2.png"] = TelegramExportArchive.Picture,
                ["outside.png"] = TelegramExportArchive.Picture,
            });
    }

    private async Task<TelegramArchiveStart> StartAsync(byte[] archive, TelegramArchiveLimits? limits = null)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var archives = ActivatorUtilities.CreateInstance<TelegramArchives>(
            scope.ServiceProvider, limits ?? TelegramArchiveLimits.Default, TimeProvider.System);
        using var content = new MemoryStream(archive);
        return await archives.StartAsync(_author, _blog, _channel, content, TelegramImportChoices.Default, Ct);
    }

    private async Task<TelegramImport> FinishedAsync(Guid id)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var import = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImports.AsNoTracking()
                    .SingleAsync(i => i.Id == id, Ct);
                if (import.Status == TelegramImportStatus.Finished)
                {
                    return import;
                }
            }

            await Task.Delay(100, deadline.Token);
        }
    }

    private async Task<(int Imported, int Skipped, int Failed)> CountsAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var items = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramImportItems.AsNoTracking()
            .Where(i => i.ImportId == id)
            .ToListAsync(Ct);
        return (
            items.Count(i => i.Outcome == TelegramImportOutcome.Imported),
            items.Count(i => i.Outcome == TelegramImportOutcome.Skipped),
            items.Count(i => i.Outcome == TelegramImportOutcome.Failed));
    }

    // The gateway of a platform with no access to Telegram: any call to it is counted, and none is expected.
    private sealed class CountingGateway : ITelegramGateway
    {
        private int _calls;

        public int Calls => _calls;

        public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) => Count();

        public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default) => Count();

        public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default) => Count();

        public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default) => Count();

        private Task Count()
        {
            Interlocked.Increment(ref _calls);
            return Task.CompletedTask;
        }
    }
}
