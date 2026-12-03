using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Moderation.Contracts;
using Platform.Testing.Api;
using SkiaSharp;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-19 (ADR-0187): an image the classifier held waits in the review queue of the moderator's workplace with its
/// link; «Одобрить» shows it to readers again, «Удалить» removes it for good with the reason «explicit» in the journal,
/// «Скрыть» does not apply; only a moderator decides.
/// </summary>
public sealed class ImageReviewApiTests(AntispamApi api) : IClassFixture<AntispamApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _user;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "image-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "image-moderator@example.com");
        _user = await SaveConfirmedAccountAsync(3, "image-user@example.com");
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO identity.account_roles (account_id, role, granted_at) VALUES (@a, @r, now())", connection);
        insert.Parameters.AddWithValue("a", _moderator);
        insert.Parameters.AddWithValue("r", Roles.Moderator);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheModeratorSeesAHeldImageInTheQueueWithItsLink()
    {
        var (image, item) = await HoldAsync();

        using var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review", _moderator);
        var listed = Assert.Single((await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray());
        Assert.Equal(
            (SpamContentKinds.Image, image, ImageReviewConsumer.TextOf(0.93)),
            (listed.GetProperty("contentKind").GetString(), listed.GetProperty("contentId").GetGuid(), listed.GetProperty("excerpt").GetString()));
        using var card = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/review/{item}", _moderator);
        Assert.Equal(HttpStatusCode.OK, card.StatusCode);
        var shown = (await card.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("image").GetString();
        Assert.StartsWith("data:image/webp;base64,", shown, StringComparison.Ordinal);
        Assert.Empty(await ImageUrlsAsync(image));
    }

    [Fact]
    public async Task AnApprovedImageIsShownToReadersAgain()
    {
        var (image, item) = await HoldAsync();

        using var approved = await SendAsync(HttpMethod.Post, $"/api/v1/moderation/review/{item}/approve", _moderator);

        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        Assert.Single(await ImageUrlsAsync(image));
        var line = await JournalLineAsync(item);
        Assert.Equal(("review_image", JournalAction.Approved, null, null), (line.Kind, line.Action, line.Reason, line.PostId));
    }

    [Fact]
    public async Task ARejectedImageIsRemovedForExplicitContent()
    {
        var (image, item) = await HoldAsync();

        using var rejected = await SendAsync(HttpMethod.Post, $"/api/v1/moderation/review/{item}/reject", _moderator);

        Assert.Equal(HttpStatusCode.NoContent, rejected.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().FindAsync(image, Ct));
        var file = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking().SingleAsync(f => f.Id == image, Ct);
        Assert.Equal(ImageCheckStatus.Rejected, file.ImageCheck);
        Assert.DoesNotContain(file.StorageKey, api.Services.GetRequiredService<InMemoryObjectStorage>().Keys);
        var line = await JournalLineAsync(item);
        Assert.Equal(("review_image", JournalAction.Rejected, "explicit"), (line.Kind, line.Action, line.Reason));
    }

    [Fact]
    public async Task AnImageIsNotHiddenAndOnlyAModeratorDecides()
    {
        var (image, item) = await HoldAsync();

        using (var hidden = await SendAsync(HttpMethod.Post, $"/api/v1/moderation/review/{item}/hide", _moderator))
        {
            Assert.Equal(HttpStatusCode.Conflict, hidden.StatusCode);
            Assert.Equal(
                AntispamEndpoints.ReviewNotApplicableCode,
                (await hidden.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        }

        using (var refused = await SendAsync(HttpMethod.Post, $"/api/v1/moderation/review/{item}/approve", _user))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        Assert.Empty(await ImageUrlsAsync(image));
    }

    // An uploaded image the classifier held, and its item in the queue, as the workers leave them.
    private async Task<(Guid Image, Guid Item)> HoldAsync()
    {
        var at = api.Time.GetUtcNow();
        var key = StorageKeys.NewOriginal();
        var png = Png();
        using (var original = new MemoryStream(png))
        {
            await api.Services.GetRequiredService<InMemoryObjectStorage>().PutAsync(key, original, FileFormats.Png.ContentType, Ct);
        }

        var file = MediaFile.Create(_author, FileFormats.Png, png.Length, key, "a.png", at);
        file.ImageChecked(0.93, ImageCheckSettings.DefaultThreshold, at);
        await api.SaveAsync<MediaDbContext>(file);
        var item = ReviewItem.Pending(
            SpamContentKinds.Image, file.Id, Guid.Empty, _author, ImageReviewConsumer.TextOf(0.93), [ImageReviewConsumer.Reason], held: true, at);
        await api.SaveAsync<ModerationDbContext>(item);
        return (file.Id, item.Id);
    }

    // A real picture: the moderator's copy is decoded and re-encoded.
    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(32, 16);
        bitmap.Erase(SKColors.Coral);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private async Task<IReadOnlyDictionary<Guid, Uri>> ImageUrlsAsync(Guid image)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaLibrary>()
            .ImageUrlsAsync([image], ImageVariant.ToWidth(640, ImageFormat.WebP), Ct);
    }

    private async Task<JournalEntry> JournalLineAsync(Guid item)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Journal.AsNoTracking()
            .SingleAsync(e => e.SanctionId == item, Ct);
    }

    private async Task<Guid> SaveConfirmedAccountAsync(int number, string email)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(number)),
            CreatedAt = api.Time.GetUtcNow(),
        };
        account.ConfirmEmail(email, email, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid account)
    {
        using var request = new HttpRequestMessage(method, path);
        request.As(account.ToString("D"));
        return await _client.SendAsync(request, Ct);
    }
}
