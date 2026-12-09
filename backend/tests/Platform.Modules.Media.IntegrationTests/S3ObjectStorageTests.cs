using System.Net;
using Platform.Modules.Media.Storage;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>E06-01: <see cref="S3ObjectStorage"/> on MinIO (the storage of compose.yaml) in Testcontainers.</summary>
public sealed class S3ObjectStorageTests(MinioFixture minio)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OriginalIsSavedReadAndRemovedInABucketCreatedOnFirstUse()
    {
        using var storage = Create($"media-{Guid.NewGuid():N}");
        var key = StorageKeys.NewOriginal();
        var bytes = SampleFiles.Png(70_000);

        Assert.Null(await storage.FindAsync(key, Ct));
        using (var content = new MemoryStream(bytes))
        {
            await storage.PutAsync(key, content, "image/png", Ct);
        }

        Assert.Equal(new StoredObject(key, "image/png", bytes.Length), await storage.FindAsync(key, Ct));
        await using (var read = (await storage.OpenReadAsync(key, Ct))!)
        {
            using var copy = new MemoryStream();
            await read.CopyToAsync(copy, Ct);
            Assert.Equal(bytes, copy.ToArray());
        }

        await storage.DeleteAsync(key, Ct);
        await storage.DeleteAsync(key, Ct);
        Assert.Null(await storage.FindAsync(key, Ct));
        Assert.Null(await storage.OpenReadAsync(key, Ct));
    }

    [Fact]
    public async Task ASignedAddressTakesOnePutWithoutAKeyUntilItExpires()
    {
        using var storage = Create($"media-{Guid.NewGuid():N}");
        using var http = new HttpClient();
        var key = StorageKeys.NewTelegramInbox();
        var bytes = SampleFiles.Png(30_000);

        var url = await storage.GetUploadUrlAsync(key, DateTimeOffset.UtcNow.AddMinutes(10), Ct);
        using (var put = await http.PutAsync(url, new ByteArrayContent(bytes), Ct))
        {
            Assert.True(put.IsSuccessStatusCode, put.StatusCode.ToString());
        }

        Assert.Equal(bytes.Length, (await storage.FindAsync(key, Ct))!.Size);
        Assert.DoesNotContain(MinioFixture.SecretKey, url.ToString(), StringComparison.Ordinal);

        // Another key is not covered by the signature, and an expired address is refused.
        var other = new UriBuilder(url) { Path = url.AbsolutePath.Replace(key, StorageKeys.NewOriginal(), StringComparison.Ordinal) }.Uri;
        using (var forged = await http.PutAsync(other, new ByteArrayContent(bytes), Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
        }

        var expired = await storage.GetUploadUrlAsync(StorageKeys.NewTelegramInbox(), DateTimeOffset.UtcNow.AddSeconds(1), Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        using (var late = await http.PutAsync(expired, new ByteArrayContent(bytes), Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, late.StatusCode);
        }
    }

    [Fact]
    public async Task AFolderIsRemovedWholeAndTheRestStays()
    {
        using var storage = Create($"media-{Guid.NewGuid():N}");
        var folder = StorageKeys.NewVideo();
        var keys = new[] { folder + "/master.m3u8", folder + "/720/index.m3u8", folder + "/720/0.ts" };
        var other = folder + "x/master.m3u8";
        foreach (var key in keys.Append(other))
        {
            await storage.PutAsync(key, new MemoryStream([1, 2, 3]), "application/octet-stream", Ct);
        }

        await storage.DeleteFolderAsync(folder, Ct);
        await storage.DeleteFolderAsync(folder, Ct);

        foreach (var key in keys)
        {
            Assert.Null(await storage.FindAsync(key, Ct));
        }

        Assert.NotNull(await storage.FindAsync(other, Ct));
    }

    [Fact]
    public async Task SecondStorageOnTheSameBucketFindsItReady()
    {
        var bucket = $"media-{Guid.NewGuid():N}";
        using var first = Create(bucket);
        using var second = Create(bucket);
        var key = StorageKeys.NewOriginal();

        await first.PutAsync(key, new MemoryStream(SampleFiles.Pdf()), "application/pdf", Ct);
        await second.PutAsync(StorageKeys.NewOriginal(), new MemoryStream(SampleFiles.Pdf()), "application/pdf", Ct);

        Assert.Equal("application/pdf", (await second.FindAsync(key, Ct))?.ContentType);
    }

    [Fact]
    public async Task ObjectIsReadFromAnOffsetToItsEnd()
    {
        using var storage = Create($"media-{Guid.NewGuid():N}");
        var key = StorageKeys.NewOriginal();
        var bytes = SampleFiles.Mp3(1000);
        await storage.PutAsync(key, new MemoryStream(bytes), "audio/mpeg", Ct);

        await using var rest = await storage.OpenReadAsync(key, 600, Ct);
        using var read = new MemoryStream();
        await rest!.CopyToAsync(read, Ct);

        Assert.Equal(bytes[600..], read.ToArray());
        Assert.Null(await storage.OpenReadAsync(StorageKeys.NewOriginal(), 10, Ct));
    }

    private S3ObjectStorage Create(string bucket) => new(new S3StorageOptions(
        minio.ServiceUrl, MediaSettings.DefaultRegion, bucket, MinioFixture.AccessKey, MinioFixture.SecretKey, CreateBucket: true));
}
