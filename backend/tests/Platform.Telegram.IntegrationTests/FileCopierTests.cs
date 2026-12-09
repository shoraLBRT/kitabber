using Microsoft.Extensions.Logging.Abstractions;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.BotApi;
using Platform.Telegram.Gateway.Files;
using Platform.Testing.Time;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// E19-06 (ADR-0240): the gateway copies a file of a message from the Bot API to the storage's signed address. A broken
/// download goes on from the bytes on the disk, also after a restart; a file over the limit is not copied; an expired
/// address is named, so the core can give a new one.
/// </summary>
public sealed class FileCopierTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "platform-telegram-files-" + Guid.NewGuid().ToString("N"));
    private readonly TimeProvider _time = TestClock.Create();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task ABrokenDownloadGoesOnFromWhereItStopped()
    {
        await using var server = await FakeFileServer.StartAsync();
        var content = Bytes(300_000);
        server.Add("video", content);
        server.CutAfter(100_000);
        server.CutAfter(50_000);
        var command = Command(server, "video");

        var answer = await Copier(server).CopyAsync(command, Ct);

        Assert.Equal(new TelegramFileCopied(command.CopyId, content.Length), answer);
        Assert.Equal(content, server.Uploaded("video"));
        // A cut line loses what was on its way, so the second range starts somewhere up to the cut.
        Assert.Equal(3, server.Ranges.Count);
        Assert.Null(server.Ranges[0]);
        Assert.All(server.Ranges.Skip(1), range => Assert.StartsWith("bytes=", range));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task AServerThatIgnoresTheRangeIsReadPastTheBytesAlreadyThere()
    {
        await using var server = await FakeFileServer.StartAsync();
        var content = Bytes(200_000);
        server.Add("audio", content);
        server.IgnoreRange = true;
        server.CutAfter(70_000);

        var answer = await Copier(server).CopyAsync(Command(server, "audio"), Ct);

        Assert.IsType<TelegramFileCopied>(answer);
        Assert.Equal(content, server.Uploaded("audio"));
    }

    [Fact]
    public async Task ADownloadThatKeepsBreakingWaitsOnTheDiskAndGoesOnAfterARestart()
    {
        await using var server = await FakeFileServer.StartAsync();
        var content = Bytes(250_000);
        server.Add("film", content);
        server.CutAfter(120_000);
        for (var i = 1; i < FileCopier.AttemptsWithoutProgress; i++)
        {
            server.CutAfter(0);
        }

        var command = Command(server, "film");
        var copier = Copier(server);

        await Assert.ThrowsAnyAsync<Exception>(() => copier.CopyAsync(command, Ct));
        var kept = new FileInfo(copier.PartPath(command.CopyId)).Length;
        Assert.InRange(kept, 1, 120_000);
        Assert.Null(server.Uploaded("film"));

        var answer = await Copier(server).CopyAsync(command, Ct);

        Assert.IsType<TelegramFileCopied>(answer);
        Assert.Equal(content, server.Uploaded("film"));
        Assert.Equal($"bytes={kept}-", server.Ranges[^1]);
    }

    [Fact]
    public async Task AFileOfAKnownSizeOverTheLimitIsNotDownloaded()
    {
        await using var server = await FakeFileServer.StartAsync();
        server.Add("big", Bytes(1000));
        var command = Command(server, "big", limit: 999);

        var answer = await Copier(server).CopyAsync(command, Ct);

        Assert.Equal(new TelegramFileNotCopied(command.CopyId, TelegramFileFailure.TooLarge), answer);
        Assert.Empty(server.Ranges);
        Assert.Null(server.Uploaded("big"));
    }

    [Fact]
    public async Task AFileOfAnUnknownSizeStopsAtTheLimit()
    {
        await using var server = await FakeFileServer.StartAsync();
        server.Add("doc", Bytes(5000), tellSize: false);
        var command = Command(server, "doc", limit: 1000);

        var answer = await Copier(server).CopyAsync(command, Ct);

        Assert.Equal(new TelegramFileNotCopied(command.CopyId, TelegramFileFailure.TooLarge), answer);
        Assert.Null(server.Uploaded("doc"));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(FakeFileServer.TooBig, TelegramFileFailure.TooLarge)]
    [InlineData("deleted", TelegramFileFailure.Unavailable)]
    public async Task AFileTelegramDoesNotGiveIsNamed(string fileId, TelegramFileFailure failure)
    {
        await using var server = await FakeFileServer.StartAsync();
        var command = Command(server, fileId);

        var answer = await Copier(server).CopyAsync(command, Ct);

        Assert.Equal(new TelegramFileNotCopied(command.CopyId, failure), answer);
    }

    [Fact]
    public async Task AnExpiredAddressIsNamed()
    {
        await using var server = await FakeFileServer.StartAsync();
        server.Add("photo", Bytes(100));
        server.RefuseUploads = true;
        var refused = Command(server, "photo");
        var late = Command(server, "photo") with { UploadUrlExpiresAt = _time.GetUtcNow() };

        Assert.Equal(new TelegramFileNotCopied(refused.CopyId, TelegramFileFailure.Expired), await Copier(server).CopyAsync(refused, Ct));
        Assert.Single(server.Ranges);
        Assert.Equal(new TelegramFileNotCopied(late.CopyId, TelegramFileFailure.Expired), await Copier(server).CopyAsync(late, Ct));
        Assert.Single(server.Ranges);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    private static byte[] Bytes(int count)
    {
        var bytes = new byte[count];
        new Random(count).NextBytes(bytes);
        return bytes;
    }

    private CopyTelegramFile Command(FakeFileServer server, string fileId, long limit = 10_000_000) =>
        new(Guid.NewGuid(), fileId, limit, server.UploadUrl(fileId), _time.GetUtcNow().AddHours(1));

    private FileCopier Copier(FakeFileServer server) => new(
        new BotApiFiles(new BotApiOptions(server.Url, FakeTelegramServer.Token)),
        new HttpFileUploads(),
        new FileCopierOptions(_folder, TimeSpan.Zero),
        _time,
        NullLogger<FileCopier>.Instance);
}
