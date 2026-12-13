using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E17-12 (ADR-0272): the audio the platform makes itself — the reading of a post aloud — is stored like an uploaded
/// audio file (type by content, the audio limit), already counted as checked, and removed by the module that made it.
/// </summary>
public sealed class GeneratedAudioTests(MediaApi api) : IClassFixture<MediaApi>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Storage.Clear();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task AGeneratedAudioFileIsStoredForItsOwnerAndRemovedAgain()
    {
        var owner = Guid.NewGuid();
        var bytes = SampleFiles.Mp3(2000);

        await using var scope = api.Services.CreateAsyncScope();
        var audio = scope.ServiceProvider.GetRequiredService<IGeneratedAudio>();
        var stored = await audio.StoreAsync(owner, bytes, Ct);

        var summary = Assert.IsType<MediaFileSummary>(stored.File);
        Assert.Equal((owner, MediaFileKind.Audio, "audio/mpeg", 2000L), (summary.OwnerAccountId, summary.Kind, summary.ContentType, summary.Size));
        var file = await FileAsync(summary.Id);
        Assert.NotNull(file);
        // Nothing a person sent: no antivirus job, served with the year-long cache at once.
        Assert.Equal(ScanStatus.Clean, file.Scan);
        await using (var stream = await api.Storage.OpenReadAsync(file.StorageKey, Ct))
        using (var copy = new MemoryStream())
        {
            await stream!.CopyToAsync(copy, Ct);
            Assert.Equal(bytes, copy.ToArray());
        }

        await audio.DeleteAsync(summary.Id, Ct);
        await audio.DeleteAsync(summary.Id, Ct);

        Assert.Null(await FileAsync(summary.Id));
        Assert.DoesNotContain(file.StorageKey, api.Storage.Keys);
    }

    [Fact]
    public async Task BytesThatAreNotAudioOrTooLargeAreRefused()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var audio = scope.ServiceProvider.GetRequiredService<IGeneratedAudio>();
        var small = new GeneratedAudioFiles(
            scope.ServiceProvider.GetRequiredService<MediaDbContext>(),
            api.Storage,
            MediaLimits.Default with { Audio = 1000 },
            api.Time);

        Assert.Equal(GeneratedAudioRefusal.UnsupportedType, (await audio.StoreAsync(Guid.NewGuid(), SampleFiles.Png(500), Ct)).Refusal);
        Assert.Equal(GeneratedAudioRefusal.UnsupportedType, (await audio.StoreAsync(Guid.NewGuid(), "<html></html>"u8.ToArray(), Ct)).Refusal);
        Assert.Equal(GeneratedAudioRefusal.TooLarge, (await audio.StoreAsync(Guid.NewGuid(), [], Ct)).Refusal);
        Assert.Equal(GeneratedAudioRefusal.TooLarge, (await small.StoreAsync(Guid.NewGuid(), SampleFiles.Mp3(2000), Ct)).Refusal);
        Assert.Empty(api.Storage.Keys);
    }

    [Fact]
    public async Task OnlyAnAudioFileIsRemoved()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        var key = StorageKeys.NewOriginal();
        var image = MediaFile.Create(Guid.NewGuid(), FileFormats.Png, 10, key, "cat.png", api.Time.GetUtcNow());
        db.Files.Add(image);
        await db.SaveChangesAsync(Ct);

        await scope.ServiceProvider.GetRequiredService<IGeneratedAudio>().DeleteAsync(image.Id, Ct);

        Assert.NotNull(await FileAsync(image.Id));
    }

    private async Task<MediaFile?> FileAsync(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, Ct);
    }
}
