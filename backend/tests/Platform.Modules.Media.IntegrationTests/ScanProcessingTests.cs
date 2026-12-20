using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Realtime;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Testing.Realtime;
using Platform.Workers;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-12 (ADR-0182): the real workers host (<see cref="WorkerHost.CreateBuilder"/>, in-memory bus and storage, the
/// fake antivirus) checks an uploaded file after the upload: the EICAR test file is marked infected, its original
/// removed and the owner's pages told; a clean file is marked clean; an unreachable scanner is retried and at last
/// leaves the file unchecked.
/// </summary>
public sealed class ScanProcessingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly RecordingPublisher _realtime = new();
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeMalwareScanner Scanner => _host.Services.GetRequiredService<FakeMalwareScanner>();

    private InMemoryObjectStorage Storage => _host.Services.GetRequiredService<InMemoryObjectStorage>();

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]);
        builder.Services.AddSingleton<IRealtimePublisher>(_realtime);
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
    public async Task TheEicarTestFileIsInfectedRemovedAndItsOwnerTold()
    {
        var owner = Guid.NewGuid();
        var (id, key) = await UploadAsync(owner, FakeMalwareScanner.Eicar);

        // The consumer saves the verdict, then removes the original, then publishes: the event is the end of the work,
        // the record alone is not (#628).
        await _realtime.WaitForAsync(
            e => e.Type == ScanMediaFileConsumer.EventType && e.Data is MediaScanState state && state.MediaId == id, _timeout, Ct);
        var file = await CheckedAsync(id);

        Assert.Equal((ScanStatus.Infected, FakeMalwareScanner.EicarThreat, 1), (file.Scan, file.Threat, file.ScanAttempts));
        Assert.NotNull(file.ScannedAt);
        Assert.DoesNotContain(key, Storage.Keys);
        var told = Assert.Single(_realtime.Published, e => e.Type == ScanMediaFileConsumer.EventType);
        Assert.Equal(RealtimeTopic.Account(owner), told.Topic);
        Assert.Equal(new MediaScanState(id, "infected"), told.Data);
    }

    [Fact]
    public async Task ACleanFileIsMarkedCleanAndKept()
    {
        var (id, key) = await UploadAsync(Guid.NewGuid(), SampleFiles.Pdf(5000));

        var file = await CheckedAsync(id);

        Assert.Equal((ScanStatus.Clean, null, 1), (file.Scan, file.Threat, file.ScanAttempts));
        Assert.Contains(key, Storage.Keys);
        Assert.Empty(_realtime.Published);
    }

    [Fact]
    public async Task AnUnreachableScannerIsRetried()
    {
        Scanner.FailuresLeft = ScanMediaFileConsumer.MaxAttempts - 1;
        var (id, _) = await UploadAsync(Guid.NewGuid(), FakeMalwareScanner.Eicar);

        var file = await CheckedAsync(id);

        Assert.Equal((ScanStatus.Infected, ScanMediaFileConsumer.MaxAttempts), (file.Scan, file.ScanAttempts));
    }

    [Fact]
    public async Task AfterTheLastAttemptTheFileIsLeftUnchecked()
    {
        Scanner.FailuresLeft = 100;
        var (id, key) = await UploadAsync(Guid.NewGuid(), SampleFiles.Pdf(500));

        var file = await CheckedAsync(id);

        Assert.Equal((ScanStatus.Unchecked, ScanMediaFileConsumer.MaxAttempts), (file.Scan, file.ScanAttempts));
        Assert.Contains(key, Storage.Keys);
    }

    [Fact]
    public async Task ARepeatedCheckOfACheckedFileDoesNothing()
    {
        var (id, _) = await UploadAsync(Guid.NewGuid(), SampleFiles.Pdf(500));
        await CheckedAsync(id);
        var scans = Scanner.Scans;

        await _host.Services.GetRequiredService<IBus>().Publish(new ScanMediaFile(id), Ct);
        await Task.Delay(500, Ct);

        Assert.Equal((1, scans), ((await CheckedAsync(id)).ScanAttempts, Scanner.Scans));
    }

    // What the upload leaves for the worker: the original in the storage, the file's record and the job.
    private async Task<(Guid Id, string Key)> UploadAsync(Guid owner, byte[] content)
    {
        var key = StorageKeys.NewOriginal();
        using (var original = new MemoryStream(content))
        {
            await Storage.PutAsync(key, original, FileFormats.Pdf.ContentType, Ct);
        }

        var file = MediaFile.Create(owner, FileFormats.Pdf, content.Length, key, "a.pdf", _at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            db.Files.Add(file);
            await db.SaveChangesAsync(Ct);
        }

        await _host.Services.GetRequiredService<IBus>().Publish(new ScanMediaFile(file.Id), Ct);
        return (file.Id, key);
    }

    private async Task<MediaFile> CheckedAsync(Guid id)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var file = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking()
                    .SingleAsync(f => f.Id == id, Ct);
                if (file.Scan != ScanStatus.Pending)
                {
                    return file;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the file {id} was not checked in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
