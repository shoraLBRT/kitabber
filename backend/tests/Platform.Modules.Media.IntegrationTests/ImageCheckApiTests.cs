using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Testing.Api;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E15-19 (ADR-0187): an uploaded image waits for the classifier shown; one the classifier held is hidden from every
/// reader — no delivery links, no preview — until a moderator decides: approved, it is shown again; rejected, it is
/// never found again and its original is removed. The moderator alone gets its link meanwhile.
/// </summary>
public sealed class ImageCheckApiTests(MediaApi api) : IClassFixture<MediaApi>, IAsyncLifetime
{
    private static readonly ImageVariant _variant = ImageVariant.ToWidth(640, ImageFormat.WebP);
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Storage.Clear();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AnUploadedImageWaitsForTheCheckShownAndAnotherFileIsNotChecked()
    {
        var image = await UploadAsync(SampleFiles.Png(500), "a.png");
        var pdf = await UploadAsync(SampleFiles.Pdf(500), "a.pdf");

        Assert.Equal(ImageCheckStatus.Pending, (await FindAsync(image)).ImageCheck);
        Assert.Equal(ImageCheckStatus.None, (await FindAsync(pdf)).ImageCheck);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().ImageUrlsAsync([image], _variant, Ct));
    }

    [Fact]
    public async Task AHeldImageIsHiddenFromReadersButShownToTheModerator()
    {
        var image = await StoreAsync(Pictures.Png(1600, 800));
        await CheckAsync(image, 0.93);

        await using var scope = api.Services.CreateAsyncScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        Assert.Empty(await library.ImageUrlsAsync([image], _variant, Ct));
        Assert.Empty(await library.ImageSourcesAsync([image], [_variant], Ct));
        Assert.Empty(await library.ImagePreviewsAsync([image], Ct));
        Assert.NotNull(await library.FindAsync(image, Ct));
        var review = await scope.ServiceProvider.GetRequiredService<IMediaModeration>().ReviewImageAsync(image, Ct);
        Assert.StartsWith("data:image/webp;base64,", review, StringComparison.Ordinal);
        var copy = Convert.FromBase64String(review!["data:image/webp;base64,".Length..]);
        Assert.Equal((800, 400), Pictures.SizeOf(copy));
    }

    [Fact]
    public async Task AnApprovedImageIsShownAgain()
    {
        var image = await UploadAsync(SampleFiles.Png(500), "a.png");
        await CheckAsync(image, 0.93);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMediaModeration>().ApproveImageAsync(image, Ct);
        }

        var file = await FindAsync(image);
        Assert.Equal(ImageCheckStatus.Approved, file.ImageCheck);
        Assert.Contains(file.StorageKey, api.Storage.Keys);
        await using var read = api.Services.CreateAsyncScope();
        Assert.Single(await read.ServiceProvider.GetRequiredService<IMediaLibrary>().ImageUrlsAsync([image], _variant, Ct));
    }

    [Fact]
    public async Task ARejectedImageIsNeverFoundAgainAndItsOriginalIsRemoved()
    {
        var image = await UploadAsync(SampleFiles.Png(500), "a.png");
        await CheckAsync(image, 0.93);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMediaModeration>().RejectImageAsync(image, Ct);
        }

        var file = await FindAsync(image);
        Assert.Equal(ImageCheckStatus.Rejected, file.ImageCheck);
        Assert.DoesNotContain(file.StorageKey, api.Storage.Keys);
        await using var read = api.Services.CreateAsyncScope();
        Assert.Null(await read.ServiceProvider.GetRequiredService<IMediaLibrary>().FindAsync(image, Ct));
        Assert.Null(await read.ServiceProvider.GetRequiredService<IMediaModeration>().ReviewImageAsync(image, Ct));
    }

    [Fact]
    public async Task ADecisionAboutAnImageNotHeldChangesNothing()
    {
        var image = await UploadAsync(SampleFiles.Png(500), "a.png");
        await CheckAsync(image, 0.1);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMediaModeration>().RejectImageAsync(image, Ct);
        }

        var file = await FindAsync(image);
        Assert.Equal(ImageCheckStatus.Passed, file.ImageCheck);
        Assert.Contains(file.StorageKey, api.Storage.Keys);
    }

    // An image larger than the upload limit here, stored as the upload would.
    private async Task<Guid> StoreAsync(byte[] png)
    {
        var key = StorageKeys.NewOriginal();
        using (var original = new MemoryStream(png))
        {
            await api.Storage.PutAsync(key, original, FileFormats.Png.ContentType, Ct);
        }

        var file = MediaFile.Create(Guid.NewGuid(), FileFormats.Png, png.Length, key, "a.png", api.Time.GetUtcNow());
        await api.SaveAsync<MediaDbContext>(file);
        return file.Id;
    }

    // What the worker leaves after the classifier answered with the default threshold.
    private async Task CheckAsync(Guid id, double score)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        var file = await db.Files.SingleAsync(f => f.Id == id, Ct);
        file.ImageChecked(score, ImageCheckSettings.DefaultThreshold, api.Time.GetUtcNow());
        await db.SaveChangesAsync(Ct);
    }

    private async Task<MediaFile> FindAsync(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking().SingleAsync(f => f.Id == id, Ct);
    }

    private async Task<Guid> UploadAsync(byte[] bytes, string fileName)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media")
        {
            Content = new MultipartFormDataContent { { content, "file", fileName } },
        };
        request.As(Guid.CreateVersion7(api.Time.GetUtcNow()).ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }
}
