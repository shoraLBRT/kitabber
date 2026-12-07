using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Media;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;
using Platform.Testing.Api;
using SkiaSharp;

namespace Platform.Modules.Messages.IntegrationTests;

/// <summary>
/// E13-04 (ADR-0215): pictures in private messages. The two participants get a picture's bytes through the API; a guest,
/// another account and the same address without a session get nothing, and neither does anyone by the picture's id
/// through the public ways of the Media module, the owner included: no post, comment, avatar or cover takes it.
/// </summary>
public sealed class MessageImageApiTests(MessagesApi api) : IClassFixture<MessagesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _anna;
    private Guid _boris;
    private Guid _vera;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private InMemoryObjectStorage Storage => api.Services.GetRequiredService<InMemoryObjectStorage>();

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Events.Clear();
        Storage.Clear();
        _client = api.CreateClient();
        _anna = await SaveAccountAsync(1, "image-anna@example.com");
        _boris = await SaveAccountAsync(2, "image-boris@example.com");
        _vera = await SaveAccountAsync(3, "image-vera@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task APictureWithoutTextReachesTheOtherSideAndBothReadIt()
    {
        var image = await UploadAsync(_anna, Picture(2400, 1200));
        var sent = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { images = new[] { image } });

        Assert.Equal(HttpStatusCode.Created, sent.Status);
        var dialog = sent.Body.GetProperty("dialogId").GetGuid();
        Assert.Equal(string.Empty, sent.Body.GetProperty("text").GetString());

        var published = JsonSerializer.SerializeToElement(api.Events.Published[^1].Data, JsonSerializerOptions.Web);
        var read = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialog}/messages", _boris);
        foreach (var message in new[] { sent.Body, published, read.Body.GetProperty("items")[0] })
        {
            var shown = Assert.Single(message.GetProperty("images").EnumerateArray());
            Assert.Equal(image, shown.GetProperty("id").GetGuid());
            Assert.Equal((1920, 960), (shown.GetProperty("width").GetInt32(), shown.GetProperty("height").GetInt32()));
            Assert.True(shown.GetProperty("available").GetBoolean());
            Assert.StartsWith("data:image/webp", shown.GetProperty("preview").GetProperty("image").GetString(), StringComparison.Ordinal);
        }

        var row = (await SendAsync(HttpMethod.Get, "/api/v1/dialogs", _boris)).Body.GetProperty("items")[0];
        Assert.Equal(1, row.GetProperty("unread").GetInt32());
        Assert.Equal(1, row.GetProperty("lastMessage").GetProperty("images").GetInt32());

        foreach (var participant in new[] { _anna, _boris })
        {
            using var response = await GetAsync(ImagePath(dialog, image), participant);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/webp", response.Content.Headers.ContentType!.MediaType);
            Assert.True(response.Headers.CacheControl is { Private: true, NoCache: true, Public: false, MaxAge: null });
            Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Cross-Origin-Resource-Policy")));
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            using var picture = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync(Ct));
            Assert.Equal((1920, 960), (picture.Width, picture.Height));
        }
    }

    [Fact]
    public async Task TheAddressOfAPictureGivesNothingToOutsiders()
    {
        var (dialog, image) = await SendPictureAsync();
        var verasDialog = (await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _vera, new { text = "Привет" })).Body.GetProperty("dialogId").GetGuid();
        using var first = await GetAsync(ImagePath(dialog, image), _boris);
        var tag = first.Headers.ETag!;

        // The guest is the same address without a session; a kept copy is asked about with its tag.
        foreach (var (reader, path, status) in new[]
                 {
                     ((Guid?)null, ImagePath(dialog, image), HttpStatusCode.Unauthorized),
                     (_vera, ImagePath(dialog, image), HttpStatusCode.NotFound),
                     (_vera, ImagePath(verasDialog, image), HttpStatusCode.NotFound),
                     (_boris, ImagePath(verasDialog, image), HttpStatusCode.NotFound),
                     (_boris, ImagePath(dialog, Guid.CreateVersion7()), HttpStatusCode.NotFound),
                 })
        {
            foreach (var condition in new[] { null, tag })
            {
                using var refused = await GetAsync(path, reader, condition);
                Assert.Equal(status, refused.StatusCode);
                Assert.False(refused.Headers.CacheControl?.Public ?? false);
                Assert.DoesNotContain("image/", refused.Content.Headers.ContentType?.ToString() ?? string.Empty, StringComparison.Ordinal);
            }
        }

        // A participant's kept copy is confirmed without sending it again.
        using var kept = await GetAsync(ImagePath(dialog, image), _boris, tag);
        Assert.Equal(HttpStatusCode.NotModified, kept.StatusCode);
    }

    [Fact]
    public async Task ThePublicWaysOfTheMediaModuleDoNotKnowAPrivatePicture()
    {
        var (_, image) = await SendPictureAsync();
        foreach (var reader in new Guid?[] { null, _anna, _boris, _vera })
        {
            foreach (var path in new[] { "", "/file", "/audio", "/video", "/video/poster.jpg", "/loop/loop.mp4" })
            {
                using var response = await GetAsync($"/api/v1/media/{image}{path}", reader);
                Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Unauthorized });
            }
        }

        await using var scope = api.Services.CreateAsyncScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var variant = ImageVariant.ToWidth(640, ImageFormat.WebP);
        Assert.Null(await library.FindAsync(image, Ct));
        Assert.Empty(await library.ImageUrlsAsync([image], variant, Ct));
        Assert.Empty(await library.ImageSourcesAsync([image], [variant], Ct));
        Assert.Empty(await library.ImagePreviewsAsync([image], Ct));
        Assert.Empty(await library.ImageLoopsAsync([image], Ct));
    }

    [Fact]
    public async Task NoPostCommentAvatarOrCoverTakesAPrivatePictureNotEvenItsOwners()
    {
        var (_, image) = await SendPictureAsync();
        await api.SaveAsync<BlogsDbContext>(
            Subsite.CreatePersonal(_anna, api.Time.GetUtcNow()), Subsite.CreatePersonal(_boris, api.Time.GetUtcNow()));
        foreach (var account in new[] { _anna, _boris })
        {
            var post = await SendAsync(HttpMethod.Post, "/api/v1/posts", account, new { title = "Пост", body = Body() });
            Assert.Equal(HttpStatusCode.Created, post.Status);
            var id = post.Body.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", account)).Status);

            // The same requests take the account's ordinary picture: only the private one is refused.
            var ordinary = await UploadAsync(account, Picture(400, 300), "/api/v1/media");
            foreach (var (media, taken) in new[] { (image, false), (ordinary, true) })
            {
                foreach (var (method, path, body) in new (HttpMethod, string, object)[]
                         {
                             (HttpMethod.Post, "/api/v1/posts", new { title = "С фото", body = Body(media) }),
                             (HttpMethod.Post, "/api/v1/posts", new { title = "С обложкой", body = Body(), cover = media }),
                             (HttpMethod.Put, "/api/v1/profiles/me", new { name = "Имя", avatarId = media }),
                             (HttpMethod.Put, "/api/v1/profiles/me/cover", new { mediaId = media }),
                             (HttpMethod.Post, $"/api/v1/posts/{id}/comments",
                                 new { text = "Фото", attachments = new[] { new { media, width = 10, height = 10 } } }),
                         })
                {
                    var answer = await SendAsync(method, path, account, body);
                    Assert.True(
                        taken ? (int)answer.Status is 200 or 201 : answer.Status == HttpStatusCode.BadRequest,
                        $"{method} {path}: {answer.Status} {answer.Body}");
                }
            }
        }
    }

    private static object Body(Guid? media = null) => new
    {
        version = 1,
        blocks = new object[]
        {
            media is { } id
                ? new { id = "b1", type = "image", data = new { media = id, width = 400, height = 300 } }
                : new { id = "b1", type = "paragraph", data = new { text = "Текст" } },
        },
    };

    [Fact]
    public async Task AMessageTakesOnlyTheSendersOwnUnsentPrivatePictures()
    {
        var (dialog, sent) = await SendPictureAsync();
        var annas = await UploadAsync(_anna, Picture(40, 30));
        var @public = await UploadAsync(_boris, Picture(40, 30), "/api/v1/media");
        api.Events.Clear();
        foreach (var (sender, images) in new (Guid, Guid[])[]
                 {
                     (_boris, [annas]),
                     (_boris, [sent]),
                     (_boris, [@public]),
                     (_boris, [Guid.CreateVersion7()]),
                     (_anna, [sent]),
                     (_anna, [annas, annas]),
                     (_anna, [annas, .. Enumerable.Range(0, DirectMessage.MaxImages).Select(_ => Guid.CreateVersion7())]),
                 })
        {
            var refused = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", sender, new { text = "Фото", images });
            Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
            Assert.True(refused.Body.GetProperty("errors").TryGetProperty("images", out _));
        }

        // A refused first message makes no dialog.
        var first = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_vera}/messages", _boris, new { images = new[] { annas } });
        Assert.Equal(HttpStatusCode.BadRequest, first.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/with/{_vera}", _boris)).Status);
        Assert.Empty(api.Events.Published);
    }

    [Fact]
    public async Task ARepeatedSendKeepsTheMessageAndItsPicturesOnce()
    {
        var images = new[] { await UploadAsync(_anna, Picture(40, 30)), await UploadAsync(_anna, Picture(30, 40)) };
        var body = new { text = "Два фото", clientId = Guid.CreateVersion7(), images };
        var first = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, body);
        var dialog = first.Body.GetProperty("dialogId").GetGuid();
        var again = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", _anna, body);

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.Status, again.Status));
        Assert.Equal(first.Body.GetProperty("id").GetGuid(), again.Body.GetProperty("id").GetGuid());
        Assert.Equal(images, again.Body.GetProperty("images").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        // Two tries at once: whichever comes second gets the message the first one kept.
        var racing = new { clientId = Guid.CreateVersion7(), images = new[] { await UploadAsync(_anna, Picture(50, 50)) } };
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", _anna, racing)));
        Assert.Single(answers, a => a.Status == HttpStatusCode.Created);
        Assert.All(answers, a => Assert.Contains(a.Status, new[] { HttpStatusCode.Created, HttpStatusCode.OK }));
        var page = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialog}/messages", _boris);
        Assert.Equal(2, page.Body.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ABlockedSenderSendsNoPictureAndStillReadsTheOldOnes()
    {
        var (dialog, old) = await SendPictureAsync();
        var image = await UploadAsync(_anna, Picture(40, 30));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{_anna}", _boris)).Status);

        var refused = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", _anna, new { images = new[] { image } });
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(MessageGate.RecipientBlockedCode, refused.Body.GetProperty("code").GetString());
        using var unsent = await GetAsync(ImagePath(dialog, image), _boris);
        Assert.Equal(HttpStatusCode.NotFound, unsent.StatusCode);
        using var read = await GetAsync(ImagePath(dialog, old), _anna);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task AHeldOrInfectedPictureIsNotShownAndTheMessageStays()
    {
        var (dialog, image) = await SendPictureAsync();
        await ChangeAsync(image, f => f.ImageChecked(0.99, 0.8, api.Time.GetUtcNow()));
        await AssertShownAsync(dialog, image, shown: false);
        await ChangeAsync(image, f => f.ImageReviewed(approved: true, api.Time.GetUtcNow()));
        await AssertShownAsync(dialog, image, shown: true);
        await ChangeAsync(image, f => f.Scanned(ScanVerdict.Infected("Eicar"), api.Time.GetUtcNow()));
        await AssertShownAsync(dialog, image, shown: false);

        // One refused by the check before it was sent does not go at all.
        var refused = await UploadAsync(_anna, Picture(40, 30));
        await ChangeAsync(refused, f => f.Scanned(ScanVerdict.Infected("Eicar"), api.Time.GetUtcNow()));
        var send = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", _anna, new { images = new[] { refused } });
        Assert.Equal(HttpStatusCode.BadRequest, send.Status);
    }

    private static string ImagePath(Guid dialog, Guid image) => $"/api/v1/dialogs/{dialog}/images/{image}";

    private static byte[] Picture(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private async Task AssertShownAsync(Guid dialog, Guid image, bool shown)
    {
        foreach (var participant in new[] { _anna, _boris })
        {
            using var response = await GetAsync(ImagePath(dialog, image), participant);
            Assert.Equal(shown ? HttpStatusCode.OK : HttpStatusCode.NotFound, response.StatusCode);
            var message = (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialog}/messages", participant)).Body.GetProperty("items")[0];
            var view = Assert.Single(message.GetProperty("images").EnumerateArray());
            Assert.Equal(shown, view.GetProperty("available").GetBoolean());
            Assert.Equal(shown ? JsonValueKind.Object : JsonValueKind.Null, view.GetProperty("preview").ValueKind);
            Assert.Equal(40, view.GetProperty("width").GetInt32());
        }
    }

    private async Task ChangeAsync(Guid image, Action<MediaFile> change)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        change(await db.Files.SingleAsync(f => f.Id == image, Ct));
        await db.SaveChangesAsync(Ct);
    }

    private async Task<(Guid Dialog, Guid Image)> SendPictureAsync()
    {
        var image = await UploadAsync(_anna, Picture(40, 30));
        var sent = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { images = new[] { image } });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        return (sent.Body.GetProperty("dialogId").GetGuid(), image);
    }

    private async Task<Guid> UploadAsync(Guid account, byte[] bytes, string path = "/api/v1/media/private")
    {
        using var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var form = new MultipartFormDataContent { { file, "file", "a.png" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.As(account.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> SaveAccountAsync(int number, string email)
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

    private async Task<HttpResponseMessage> GetAsync(string path, Guid? account, EntityTagHeaderValue? known = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (known is not null)
        {
            request.Headers.IfNoneMatch.Add(known);
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, Guid account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.As(account.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}
