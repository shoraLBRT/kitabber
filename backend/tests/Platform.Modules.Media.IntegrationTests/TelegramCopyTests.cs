using System.Collections.Concurrent;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Telegram;
using Platform.Modules.Media.Uploads;
using Platform.Telegram.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E19-06 (ADR-0240): the real workers host (in-memory bus and storage) copies the files of a Telegram post. The test
/// plays the gateway: it takes the command, puts the bytes where the signed address points and answers. The file then
/// goes into the owner's library through the upload, so the platform serves it from its own storage; a file over the
/// limit of its kind is refused and left to the post's note with the link to the original.
/// </summary>
public sealed class TelegramCopyTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private readonly RecordingGateway _gateway = new();
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private InMemoryObjectStorage Storage => _host.Services.GetRequiredService<InMemoryObjectStorage>();

    private IBus Bus => _host.Services.GetRequiredService<IBus>();

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]);
        builder.Services.AddSingleton<ITelegramGateway>(_gateway);
        _host = builder.Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.MigrateAsync(Ct);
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
    public async Task ACopiedPhotoIsServedFromThePlatformsStorage()
    {
        var owner = Guid.NewGuid();
        var picture = Pictures.Png(8, 8);
        await Bus.Publish(new CopyTelegramMedia(owner, [new TelegramMediaFile("photo", "file-1", "unique-1", picture.Length)]), Ct);

        var command = await CommandAsync(1);
        Assert.Equal(("file-1", MediaLimits.Default.Image), (command.FileId, command.Limit));
        Assert.Equal(InMemoryObjectStorage.UploadScheme, command.UploadUrl.Scheme);
        await Storage.AcceptAsync(command.UploadUrl, picture, Ct);
        var inbox = Assert.Single(Storage.Keys, k => k.StartsWith(StorageKeys.TelegramInboxPrefix, StringComparison.Ordinal));
        await Bus.Publish(new TelegramFileCopied(command.CopyId, picture.Length), Ct);

        var copy = await FinishedAsync(owner, "unique-1");
        Assert.Equal(TelegramFileCopyStatus.Stored, copy.Status);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var file = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking()
                .SingleAsync(f => f.Id == copy.MediaFileId, Ct);
            Assert.Equal((owner, MediaKind.Image), (file.OwnerAccountId, file.Kind));
            Assert.StartsWith(StorageKeys.OriginalsPrefix, file.StorageKey, StringComparison.Ordinal);
            Assert.Contains(file.StorageKey, Storage.Keys);

            var found = await scope.ServiceProvider.GetRequiredService<ITelegramMediaCopies>()
                .FindAsync(owner, ["unique-1", "unknown"], Ct);
            Assert.Equal(new TelegramMediaCopy("unique-1", true, file.Id, file.Size, null), Assert.Single(found));
        }

        Assert.DoesNotContain(inbox, Storage.Keys);
    }

    [Fact]
    public async Task AFileOverTheLimitOfItsKindIsRefusedWithoutAskingTheGateway()
    {
        var owner = Guid.NewGuid();
        await Bus.Publish(
            new CopyTelegramMedia(owner, [new TelegramMediaFile("video", "file-2", "unique-2", MediaLimits.Default.Video + 1)]), Ct);

        var copy = await FinishedAsync(owner, "unique-2");

        Assert.Equal((TelegramFileCopyStatus.Refused, TelegramMediaFailure.TooLarge), (copy.Status, copy.Failure));
        Assert.Empty(_gateway.Commands);
    }

    [Fact]
    public async Task AFileTheGatewayFindsTooLargeOrUnavailableIsRefused()
    {
        var owner = Guid.NewGuid();
        await Bus.Publish(
            new CopyTelegramMedia(owner, [new TelegramMediaFile("document", "file-3", "unique-3"), new TelegramMediaFile("voice", "file-4", "unique-4")]),
            Ct);
        await CommandAsync(2);
        var commands = _gateway.Commands.ToDictionary(c => c.FileId);
        Assert.Equal(MediaLimits.Default.Largest, commands["file-3"].Limit);
        Assert.Equal(MediaLimits.Default.Audio, commands["file-4"].Limit);

        await Bus.Publish(new TelegramFileNotCopied(commands["file-3"].CopyId, TelegramFileFailure.TooLarge), Ct);
        await Bus.Publish(new TelegramFileNotCopied(commands["file-4"].CopyId, TelegramFileFailure.Unavailable), Ct);

        Assert.Equal(TelegramMediaFailure.TooLarge, (await FinishedAsync(owner, "unique-3")).Failure);
        Assert.Equal(TelegramMediaFailure.Unavailable, (await FinishedAsync(owner, "unique-4")).Failure);
    }

    [Fact]
    public async Task AFileTheUploadDoesNotAcceptIsRefused()
    {
        var owner = Guid.NewGuid();
        await Bus.Publish(new CopyTelegramMedia(owner, [new TelegramMediaFile("document", "file-5", "unique-5", FileName: "a.exe")]), Ct);
        var command = await CommandAsync(1);
        await Storage.AcceptAsync(command.UploadUrl, [0x4D, 0x5A, 0x90, 0x00, 0x03], Ct);

        await Bus.Publish(new TelegramFileCopied(command.CopyId, 5), Ct);

        var copy = await FinishedAsync(owner, "unique-5");
        Assert.Equal((TelegramFileCopyStatus.Refused, TelegramMediaFailure.UnsupportedType), (copy.Status, copy.Failure));
        Assert.DoesNotContain(Storage.Keys, k => k.StartsWith(StorageKeys.TelegramInboxPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnExpiredAddressIsGivenAnewAFewTimesAndAnOldAnswerIsIgnored()
    {
        var owner = Guid.NewGuid();
        await Bus.Publish(new CopyTelegramMedia(owner, [new TelegramMediaFile("photo", "file-6", "unique-6")]), Ct);
        var first = await CommandAsync(1);

        await Bus.Publish(new TelegramFileNotCopied(first.CopyId, TelegramFileFailure.Expired), Ct);
        var second = await CommandAsync(2);
        Assert.NotEqual(first.CopyId, second.CopyId);
        Assert.Equal(first.UploadUrl, second.UploadUrl);

        // The answer to the first command comes late: the copy waits for the second one.
        await Bus.Publish(new TelegramFileCopied(first.CopyId, 10), Ct);
        await Bus.Publish(new TelegramFileNotCopied(second.CopyId, TelegramFileFailure.Expired), Ct);
        var third = await CommandAsync(TelegramMediaCopies.MaxRequests);
        await Bus.Publish(new TelegramFileNotCopied(third.CopyId, TelegramFileFailure.Expired), Ct);

        var copy = await FinishedAsync(owner, "unique-6");
        Assert.Equal((TelegramMediaFailure.Unavailable, TelegramMediaCopies.MaxRequests), (copy.Failure, copy.Requests));
    }

    [Fact]
    public async Task TheSameFileIsCopiedOnce()
    {
        var owner = Guid.NewGuid();
        var file = new TelegramMediaFile("photo", "file-7", "unique-7");
        await Bus.Publish(new CopyTelegramMedia(owner, [file, file]), Ct);
        await CommandAsync(1);
        await Bus.Publish(new CopyTelegramMedia(owner, [file with { FileId = "file-7-again" }]), Ct);
        await Bus.Publish(new CopyTelegramMedia(Guid.NewGuid(), [file]), Ct);

        await CommandAsync(2);
        await Task.Delay(500, Ct);

        Assert.Equal(2, _gateway.Commands.Count);
    }

    private async Task<CopyTelegramFile> CommandAsync(int count)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (_gateway.Commands.Count < count)
        {
            Assert.True(DateTime.UtcNow < deadline, $"the gateway got no command {count} in {_timeout.TotalSeconds:0}s");
            await Task.Delay(50, Ct);
        }

        // The recording gateway sees the command inside the consumer; the real one gets it from the outbox after the
        // commit. The test answers only once the copy is saved with it, as the gateway would.
        var command = _gateway.Commands[count - 1];
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<MediaDbContext>().TelegramCopies.AsNoTracking()
                    .AnyAsync(c => c.RequestId == command.CopyId, Ct))
                {
                    return command;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the command {count} was not saved in {_timeout.TotalSeconds:0}s");
            await Task.Delay(50, Ct);
        }
    }

    private async Task<TelegramFileCopy> FinishedAsync(Guid owner, string fileUniqueId)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var copy = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().TelegramCopies.AsNoTracking()
                    .SingleOrDefaultAsync(c => c.OwnerAccountId == owner && c.FileUniqueId == fileUniqueId, Ct);
                if (copy is { Finished: true })
                {
                    return copy;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the copy of {fileUniqueId} did not finish in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    // The gateway as the core sees it: the commands are kept for the test to answer.
    private sealed class RecordingGateway : ITelegramGateway
    {
        private readonly ConcurrentQueue<CopyTelegramFile> _commands = new();

        public IReadOnlyList<CopyTelegramFile> Commands => [.. _commands];

        public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default) => Task.CompletedTask;

        public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default) => Task.CompletedTask;

        public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default)
        {
            _commands.Enqueue(command);
            return Task.CompletedTask;
        }
    }
}
