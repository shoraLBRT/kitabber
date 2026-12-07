using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs;
using Platform.Modules.Comments;
using Platform.Modules.Media.Cleanup;
using Platform.Modules.Media.LinkCards;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.Videos;
using Platform.Modules.Messages;
using Platform.Modules.Posts;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-13 (ADR-0193): in the real workers host the cleanup removes a file older than the retention that nothing names —
/// its original, its transcoded video and its row — and leaves alone a younger one, a held image, and every file a post,
/// a version, a comment, a blog or a link card names. A dry run only counts.
/// </summary>
public sealed class MediaCleanupTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private static readonly DateTimeOffset _old = _now.AddDays(-MediaCleanupSettings.DefaultRetentionDays - 1);
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private InMemoryObjectStorage Storage => _host.Services.GetRequiredService<InMemoryObjectStorage>();

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        _host = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Media:Cleanup:IntervalHours", "0", "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]).Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<MessagesDbContext>().Database.MigrateAsync(Ct);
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
    public async Task AnUnusedFileOlderThanTheRetentionIsRemovedWithItsVideo()
    {
        var unused = await StoreAsync(_old);
        var video = await StoreAsync(_old, FileFormats.Mp4);
        var folder = StorageKeys.NewVideo();
        await Storage.PutAsync(folder + "/master.m3u8", new MemoryStream([1]), "application/vnd.apple.mpegurl", Ct);
        await Storage.PutAsync(folder + "/720/0.ts", new MemoryStream([1]), "video/mp2t", Ct);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            var transcoded = MediaVideo.Queue(video.Id, video.OwnerAccountId, _old);
            transcoded.Start(_old);
            transcoded.Complete(folder, ["720"], _old);
            db.Videos.Add(transcoded);
            await db.SaveChangesAsync(Ct);
        }

        var young = await StoreAsync(_now.AddDays(-MediaCleanupSettings.DefaultRetentionDays + 1));

        var pass = await RunAsync();

        Assert.Equal(new MediaCleanupPass(2, 2, unused.Size + video.Size, DryRun: false), pass);
        Assert.Equal([young.Id], await FileIdsAsync());
        Assert.Equal([young.StorageKey], Storage.Keys);
        await using var check = _host.Services.CreateAsyncScope();
        Assert.False(await check.ServiceProvider.GetRequiredService<MediaDbContext>().Videos.AnyAsync(Ct));
    }

    [Fact]
    public async Task FilesThatContentNamesAndAHeldImageAreUntouched()
    {
        var inBody = await StoreAsync(_old);
        var cover = await StoreAsync(_old);
        var inVersion = await StoreAsync(_old);
        var attachment = await StoreAsync(_old);
        var avatar = await StoreAsync(_old);
        var blogCover = await StoreAsync(_old);
        var cardImage = await StoreAsync(_old);
        var held = await StoreAsync(_old, held: true);
        var unused = await StoreAsync(_old);
        var author = Guid.CreateVersion7(_old);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var posts = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var draft = Post.CreateDraft(author, Guid.CreateVersion7(_old), "Черновик", ImageBody(inBody.Id), _old);
            draft.Configure(cover.Id, PostCommentPolicy.Everyone);
            var edited = Post.CreateDraft(author, Guid.CreateVersion7(_old), "Был с картинкой", ImageBody(inVersion.Id), _old);
            posts.Posts.AddRange(draft, edited);
            posts.PostVersions.Add(PostVersion.Of(edited, 1, PostVersionKind.Published, _old));
            edited.Edit(edited.BlogId, "Без картинки", Post.EmptyBody, _old);
            await posts.SaveChangesAsync(Ct);

            var comments = scope.ServiceProvider.GetRequiredService<CommentsDbContext>();
            var comment = Comment.CreateNative(author, draft.Id, null, "С картинкой", _old);
            comments.Comments.Add(comment);
            comments.Attachments.Add(new CommentAttachment
            {
                CommentId = comment.Id,
                Position = 0,
                MediaId = attachment.Id,
                Kind = CommentAttachmentKind.Image,
            });
            await comments.SaveChangesAsync(Ct);

            var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            var blog = Subsite.CreatePersonal(author, _old);
            blog.SetAvatar(avatar.Id);
            blog.SetCover(blogCover.Id, 50);
            blogs.Subsites.Add(blog);
            await blogs.SaveChangesAsync(Ct);

            var media = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            media.LinkCards.Add(new StoredLinkCard
            {
                Id = Guid.CreateVersion7(_old),
                OwnerAccountId = author,
                Url = "https://example.org/",
                Host = "example.org",
                ImageMediaId = cardImage.Id,
                CreatedAt = _old,
            });
            await media.SaveChangesAsync(Ct);
        }

        var pass = await RunAsync();

        Assert.Equal((8, 1), (pass.Checked, pass.Removed));
        var kept = new[] { inBody, cover, inVersion, attachment, avatar, blogCover, cardImage, held };
        Assert.Equal(kept.Select(f => f.Id).Order(), (await FileIdsAsync()).Order());
        Assert.Equal(kept.Select(f => f.StorageKey).Order(StringComparer.Ordinal), Storage.Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(unused.StorageKey, Storage.Keys);
    }

    /// <summary>E13-04 (ADR-0215): a picture lives as long as its message; one never sent, or left without it, goes.</summary>
    [Fact]
    public async Task APictureIsKeptWhileItsMessageIs()
    {
        var sent = await StoreAsync(_old);
        var unsent = await StoreAsync(_old);
        var (first, second) = Dialog.Pair(Guid.CreateVersion7(_old), Guid.CreateVersion7(_old));
        var dialog = new Dialog
        {
            Id = Guid.CreateVersion7(_old),
            FirstAccountId = first,
            SecondAccountId = second,
            CreatedAt = _old,
            LastMessageAt = _old,
        };
        var message = Guid.CreateVersion7(_old);
        await using var scope = _host.Services.CreateAsyncScope();
        var messages = scope.ServiceProvider.GetRequiredService<MessagesDbContext>();
        messages.Dialogs.Add(dialog);
        messages.Messages.Add(new DirectMessage
        {
            Id = message,
            DialogId = dialog.Id,
            SenderAccountId = first,
            Text = string.Empty,
            SentAt = _old,
            Images = [new MessageImage { MediaId = sent.Id, MessageId = message, Position = 0 }],
        });
        await messages.SaveChangesAsync(Ct);

        Assert.Equal(1, (await RunAsync()).Removed);
        Assert.Equal([sent.StorageKey], Storage.Keys);
        Assert.DoesNotContain(unsent.Id, await FileIdsAsync());

        await messages.Messages.Where(m => m.Id == message).ExecuteDeleteAsync(Ct);
        Assert.Equal(1, (await RunAsync()).Removed);
        Assert.Empty(Storage.Keys);
    }

    [Fact]
    public async Task ADryRunOnlyCountsWhatWouldBeRemoved()
    {
        var unused = await StoreAsync(_old);

        var pass = await RunAsync(dryRun: true);

        Assert.Equal(new MediaCleanupPass(1, 1, unused.Size, DryRun: true), pass);
        Assert.Equal([unused.Id], await FileIdsAsync());
        Assert.Equal([unused.StorageKey], Storage.Keys);
    }

    [Fact]
    public void TheSettingsHaveDefaultsAndRefuseValuesOutOfRange()
    {
        var defaults = MediaCleanupSettings.Read(new ConfigurationBuilder().Build());
        Assert.Equal(new MediaCleanupSettings(TimeSpan.FromHours(24), TimeSpan.FromDays(30), DryRun: false), defaults);
        var dry = MediaCleanupSettings.Read(Config(MediaCleanupSettings.DryRunKey, "true"));
        Assert.True(dry.DryRun);
        Assert.Throws<InvalidOperationException>(() => MediaCleanupSettings.Read(Config(MediaCleanupSettings.RetentionDaysKey, "0")));
        Assert.Throws<InvalidOperationException>(() => MediaCleanupSettings.Read(Config(MediaCleanupSettings.IntervalHoursKey, "-1")));
        Assert.Throws<InvalidOperationException>(() => MediaCleanupSettings.Read(Config(MediaCleanupSettings.DryRunKey, "yes")));
    }

    private static IConfiguration Config(string key, string value) =>
        new ConfigurationBuilder().AddInMemoryCollection([new(key, value)]).Build();

    private static string ImageBody(Guid mediaId) =>
        """{"version":1,"blocks":[{"type":"image","data":{"media":""" + "\"" + mediaId.ToString("D") + "\"" + ""","caption":""}}]}""";

    private async Task<MediaCleanupPass> RunAsync(bool dryRun = false)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var pass = await scope.ServiceProvider.GetRequiredService<MediaCleanup>().RunAsync(Ct, dryRun);
        return Assert.IsType<MediaCleanupPass>(pass);
    }

    private async Task<List<Guid>> FileIdsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.Select(f => f.Id).ToListAsync(Ct);
    }

    private async Task<MediaFile> StoreAsync(DateTimeOffset at, FileFormat? format = null, bool held = false)
    {
        var key = StorageKeys.NewOriginal();
        var size = Random.Shared.Next(100, 1000);
        await Storage.PutAsync(key, new MemoryStream(new byte[size]), "application/octet-stream", Ct);
        var file = MediaFile.Create(Guid.CreateVersion7(at), format ?? FileFormats.Png, size, key, null, at);
        if (held)
        {
            file.ImageChecked(0.99, 0.8, at);
        }

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        db.Files.Add(file);
        await db.SaveChangesAsync(Ct);
        return file;
    }
}
