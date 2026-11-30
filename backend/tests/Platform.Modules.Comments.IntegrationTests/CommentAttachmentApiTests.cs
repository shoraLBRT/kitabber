using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity;
using Platform.Modules.Media;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Posts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E09-10: pictures and a video attached to a comment through <c>POST /api/v1/posts/{postId}/comments</c> — the
/// server keeps only the author's own uploads within the limits, the tree and the branch carry them with their sources,
/// and a deleted comment shows none (ADR-0139).
/// </summary>
public sealed class CommentAttachmentApiTests(CommentsApi api) : IClassFixture<CommentsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _reader;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _reader = await SaveConfirmedAccountAsync(1, "reader@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ImagesAttachedWithoutTextComeWithTheTreeAndTheBranch()
    {
        var post = await SavePostAsync();
        var first = await SaveFileAsync(_reader, FileFormats.Gif);
        var second = await SaveFileAsync(_reader, FileFormats.Png);

        using var created = await CommentAsync(
            post, "", [new { media = first, width = 640, height = 480 }, new { media = second, width = 300, height = 900 }]);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var comment = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(string.Empty, comment.GetProperty("text").GetString());
        AssertImages(comment, first, second);

        using var tree = await GetAsync($"/api/v1/posts/{post}/comments");
        AssertImages(tree.RootElement.GetProperty("comments")[0], first, second);
        using var branch = await GetAsync($"/api/v1/comments/{comment.GetProperty("id").GetGuid()}/branch");
        AssertImages(branch.RootElement.GetProperty("comments")[0], first, second);
    }

    [Fact]
    public async Task AnAnimatedGifComesWithItsLoopingVideo()
    {
        var post = await SavePostAsync();
        var gif = await SaveFileAsync(_reader, FileFormats.Gif);
        var still = await SaveFileAsync(_reader, FileFormats.Gif);
        var loop = MediaLoop.Queue(gif, api.Time.GetUtcNow());
        loop.Start(api.Time.GetUtcNow());
        loop.Complete(StorageKeys.NewLoop(), 100, null, api.Time.GetUtcNow());
        await api.SaveAsync<MediaDbContext>(loop);

        using var created = await CommentAsync(
            post, "", [new { media = gif, width = 320, height = 240 }, new { media = still, width = 320, height = 240 }]);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachments = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("attachments");
        var shown = attachments[0].GetProperty("loop");
        Assert.Equal($"/api/v1/media/{gif}/loop/loop.mp4", shown.GetProperty("mp4Url").GetString());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("webmUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, attachments[1].GetProperty("loop").ValueKind);
    }

    [Fact]
    public async Task AVideoIsAttachedWithoutPictureSources()
    {
        var post = await SavePostAsync();
        var video = await SaveFileAsync(_reader, FileFormats.Mp4);

        using var created = await CommentAsync(post, "Смотрите", [new { media = video }]);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachment = Assert.Single(
            (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("attachments").EnumerateArray());
        Assert.Equal("video", attachment.GetProperty("kind").GetString());
        Assert.Equal(video, attachment.GetProperty("media").GetGuid());
        Assert.Empty(attachment.GetProperty("sources").EnumerateArray());
    }

    [Fact]
    public async Task TheServerRefusesOthersFilesAndTooManyAttachments()
    {
        var post = await SavePostAsync();
        var stranger = await SaveConfirmedAccountAsync(2, "stranger@example.com");
        var others = await SaveFileAsync(stranger, FileFormats.Png);
        var images = new List<object>();
        for (var i = 0; i < CommentAttachments.MaxImages + 1; i++)
        {
            images.Add(new { media = await SaveFileAsync(_reader, FileFormats.Png), width = 10, height = 10 });
        }

        var video = await SaveFileAsync(_reader, FileFormats.Mp4);
        var image = await SaveFileAsync(_reader, FileFormats.Png);

        using var notOwn = await CommentAsync(post, "Чужое", [new { media = others, width = 10, height = 10 }]);
        using var tooMany = await CommentAsync(post, "Много", images);
        using var mixed = await CommentAsync(
            post, "Вместе", [new { media = video }, new { media = image, width = 10, height = 10 }]);
        using var empty = await CommentAsync(post, " ", []);

        Assert.Equal(["attachments[0].media"], await ErrorFieldsOf(notOwn));
        Assert.Equal(["attachments"], await ErrorFieldsOf(tooMany));
        Assert.Equal(["attachments"], await ErrorFieldsOf(mixed));
        Assert.Equal(["text"], await ErrorFieldsOf(empty));
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommentsDbContext>();
        Assert.Equal(0, await db.Comments.CountAsync(Ct));
        Assert.Equal(0, await db.Attachments.CountAsync(Ct));
    }

    [Fact]
    public async Task ADeletedCommentWithRepliesShowsNoAttachments()
    {
        var post = await SavePostAsync();
        var image = await SaveFileAsync(_reader, FileFormats.Png);
        using var created = await CommentAsync(post, "С картинкой", [new { media = image, width = 10, height = 10 }]);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var reply = await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{post}/comments", JsonSerializer.Serialize(new { text = "Ответ", parentId = id }));
        Assert.Equal(HttpStatusCode.Created, reply.StatusCode);

        using var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{id}", null);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var tree = await GetAsync($"/api/v1/posts/{post}/comments");
        var stub = tree.RootElement.GetProperty("comments")[0];
        Assert.True(stub.GetProperty("deleted").GetBoolean());
        Assert.Empty(stub.GetProperty("attachments").EnumerateArray());
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Attachments.CountAsync(Ct));
    }

    [Fact]
    public async Task ACommentOfOnlyAPictureKeepsAnEmptyTextOnEdit()
    {
        var post = await SavePostAsync();
        var image = await SaveFileAsync(_reader, FileFormats.Png);
        using var created = await CommentAsync(post, "Подпись", [new { media = image, width = 10, height = 10 }]);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using var edited = await SendAsync(
            HttpMethod.Patch, $"/api/v1/comments/{id}", JsonSerializer.Serialize(new { text = "" }));

        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var comment = await edited.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(string.Empty, comment.GetProperty("text").GetString());
        Assert.Single(comment.GetProperty("attachments").EnumerateArray());
    }

    private static void AssertImages(JsonElement comment, Guid first, Guid second)
    {
        var attachments = comment.GetProperty("attachments").EnumerateArray().ToList();
        Assert.Equal([first, second], attachments.Select(a => a.GetProperty("media").GetGuid()));
        Assert.All(attachments, a => Assert.Equal("image", a.GetProperty("kind").GetString()));
        Assert.Equal(640, attachments[0].GetProperty("width").GetInt32());
        Assert.Equal(900, attachments[1].GetProperty("height").GetInt32());
        Assert.All(attachments, a => Assert.Equal(
            CommentAttachments.Variants.Count, a.GetProperty("sources").GetArrayLength()));
    }

    private async Task<Guid> SaveFileAsync(Guid owner, FileFormat format)
    {
        var file = MediaFile.Create(owner, format, 1000, StorageKeys.NewOriginal(), "file", api.Time.GetUtcNow());
        await api.SaveAsync<MediaDbContext>(file);
        return file.Id;
    }

    private Task<HttpResponseMessage> CommentAsync(Guid postId, string text, IEnumerable<object> attachments) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/posts/{postId}/comments",
            JsonSerializer.Serialize(new { text, attachments }));

    private async Task<JsonDocument> GetAsync(string path)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<Guid> SavePostAsync()
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(
            Guid.CreateVersion7(now), Guid.CreateVersion7(now), "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return post.Id;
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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? content)
    {
        using var request = new HttpRequestMessage(method, path);
        if (content is not null)
        {
            request.Content = new StringContent(content, Encoding.UTF8, "application/json");
        }

        request.As(_reader.ToString("D"));
        return await _client.SendAsync(request, Ct);
    }

    private static async Task<string[]> ErrorFieldsOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").EnumerateObject()
            .Select(e => e.Name).Order(StringComparer.Ordinal)];
    }
}
