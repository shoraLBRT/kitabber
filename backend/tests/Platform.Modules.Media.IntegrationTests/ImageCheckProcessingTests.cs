using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E15-19 (ADR-0187): the real workers host (<see cref="WorkerHost.CreateBuilder"/>, in-memory bus and storage, the
/// fake classifier, the threshold set to 0.5) checks an uploaded image: one scored at or above the threshold is held and
/// queued for a moderator in the review queue of the Moderation module; one below passes; an unreachable classifier is
/// retried; a repeated message does nothing.
/// </summary>
public sealed class ImageCheckProcessingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset _at = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeImageClassifier Classifier => _host.Services.GetRequiredService<FakeImageClassifier>();

    private InMemoryObjectStorage Storage => _host.Services.GetRequiredService<InMemoryObjectStorage>();

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Media:ImageCheck:Provider", "Fake", "--Media:ImageCheck:Threshold", "0.5",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]);
        _host = builder.Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Database.MigrateAsync(Ct);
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
    public async Task AnImageAtTheConfiguredThresholdIsHeldAndQueuedForAModerator()
    {
        var owner = Guid.NewGuid();
        var id = await UploadAsync(owner, FakeImageClassifier.Marked(SampleFiles.Png(300), 50));

        var file = await CheckedAsync(id);

        Assert.Equal((ImageCheckStatus.Held, 0.5), (file.ImageCheck, file.RiskScore));
        var item = await QueuedAsync(id);
        Assert.Equal(
            (SpamContentKinds.Image, owner, Guid.Empty, true, ReviewStatuses.Pending),
            (item.ContentKind, item.AuthorAccountId, item.PostId, item.Held, item.Status));
        Assert.Equal([ImageReviewConsumer.Reason], item.Reasons);
        Assert.Equal(ImageReviewConsumer.TextOf(0.5), item.Text);
    }

    [Fact]
    public async Task AnImageBelowTheThresholdPassesAndIsNotQueued()
    {
        var id = await UploadAsync(Guid.NewGuid(), FakeImageClassifier.Marked(SampleFiles.Png(300), 49));

        var file = await CheckedAsync(id);

        Assert.Equal((ImageCheckStatus.Passed, 0.49), (file.ImageCheck, file.RiskScore));
        await Task.Delay(300, Ct);
        Assert.False(await AnyQueuedAsync(id));
    }

    [Fact]
    public async Task AnUnreachableClassifierIsRetried()
    {
        Classifier.FailuresLeft = 2;
        var id = await UploadAsync(Guid.NewGuid(), FakeImageClassifier.Marked(SampleFiles.Png(300), 90));

        var file = await CheckedAsync(id);

        Assert.Equal(ImageCheckStatus.Held, file.ImageCheck);
        Assert.Equal(3, Classifier.Calls);
        await QueuedAsync(id);
    }

    [Fact]
    public async Task ARepeatedCheckOfACheckedImageDoesNothing()
    {
        var id = await UploadAsync(Guid.NewGuid(), FakeImageClassifier.Marked(SampleFiles.Png(300), 90));
        await CheckedAsync(id);
        await QueuedAsync(id);
        var calls = Classifier.Calls;

        await _host.Services.GetRequiredService<IBus>().Publish(new CheckImage(id), Ct);
        await Task.Delay(500, Ct);

        Assert.Equal(calls, Classifier.Calls);
        await using var scope = _host.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().ReviewItems.CountAsync(i => i.ContentId == id, Ct));
    }

    // What the upload leaves for the worker: the original in the storage, the image's record and the job.
    private async Task<Guid> UploadAsync(Guid owner, byte[] content)
    {
        var key = StorageKeys.NewOriginal();
        using (var original = new MemoryStream(content))
        {
            await Storage.PutAsync(key, original, FileFormats.Png.ContentType, Ct);
        }

        var file = MediaFile.Create(owner, FileFormats.Png, content.Length, key, "a.png", _at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            db.Files.Add(file);
            await db.SaveChangesAsync(Ct);
        }

        await _host.Services.GetRequiredService<IBus>().Publish(new CheckImage(file.Id), Ct);
        return file.Id;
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
                if (file.ImageCheck != ImageCheckStatus.Pending)
                {
                    return file;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the image {id} was not checked in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    private async Task<ReviewItem> QueuedAsync(Guid id)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var item = await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().ReviewItems.AsNoTracking()
                    .SingleOrDefaultAsync(i => i.ContentId == id, Ct);
                if (item is not null)
                {
                    return item;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the image {id} was not queued in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    private async Task<bool> AnyQueuedAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().ReviewItems.AnyAsync(i => i.ContentId == id, Ct);
    }
}
