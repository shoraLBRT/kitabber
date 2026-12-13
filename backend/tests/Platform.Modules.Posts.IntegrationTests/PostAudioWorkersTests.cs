using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs;
using Platform.Modules.Media;
using Platform.Modules.Moderation;
using Platform.Modules.Polls;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E17-12 (ADR-0272): the real workers host with the fake provider. <see cref="PostChanged"/> of a long published post
/// reaches the module's consumer through its inbox, and the pass reads it aloud a moment later and keeps the file in the
/// media storage; a short post gets none, and the author's switch, handled by the workers, removes the file.
/// </summary>
public sealed class PostAudioWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);
    private readonly Guid _author = Guid.CreateVersion7();
    private IHost _host = null!;
    private Guid _blog;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Antivirus:Provider", "Fake",
                "--Mail:Provider", "InMemory", $"--{PostAudioSettings.ProviderKey}", "Fake",
                $"--{PostAudioSettings.MinLengthKey}", "300", $"--{PostAudioSettings.IntervalSecondsKey}", "1",
                $"--ConnectionStrings:Platform={database}"]);
        _host = builder.Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PollsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Database.MigrateAsync(Ct);
                var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
                var blog = Subsite.CreatePersonal(_author, DateTimeOffset.UtcNow);
                blogs.Subsites.Add(blog);
                await blogs.SaveChangesAsync(Ct);
                _blog = blog.Id;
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
    public async Task TheEventOfALongPostLeadsToItsReadingAndTheSwitchRemovesIt()
    {
        var text = "Огород осенью: первое предложение. Второе предложение о деле. "
            + string.Join(' ', Enumerable.Repeat("Ещё одно предложение, чтобы текст был длинным.", 10));
        var longPost = await SavePostAsync(text);
        var shortPost = await SavePostAsync("Поливаем вечером.");

        await ConsumedAsync(await PublishAsync(new PostChanged(shortPost, DateTimeOffset.UtcNow)));
        await ConsumedAsync(await PublishAsync(new PostChanged(longPost, DateTimeOffset.UtcNow)));

        var audio = await ReadyAsync(longPost);
        Assert.Equal("fake", audio.Provider);
        var media = audio.MediaId!.Value;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<PostsDbContext>().PostAudios
                .AnyAsync(a => a.PostId == shortPost, Ct));
            var file = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking()
                .SingleAsync(f => f.Id == media, Ct);
            Assert.Equal(("audio/wav", _author), (file.ContentType, file.OwnerAccountId));
        }

        // The author turned it off: the API saved the switch, the workers remove the file.
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var row = await db.PostAudios.SingleAsync(a => a.PostId == longPost, Ct);
            row.Switch(false, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(Ct);
        }

        await ConsumedAsync(await PublishAsync(new PostAudioRequested(longPost)));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AnyAsync(f => f.Id == media, Ct));
        }
    }

    private async Task<Guid> SavePostAsync(string text)
    {
        var now = DateTimeOffset.UtcNow;
        var post = Post.CreateDraft(
            _author, _blog, null,
            $$$"""{"version": 1, "blocks": [{"id": "p1", "type": "paragraph", "data": {"text": {{{JsonSerializer.Serialize(text)}}}}}]}""",
            now);
        post.Publish(now);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        db.Posts.Add(post);
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private async Task<Guid> PublishAsync(object message)
    {
        var id = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(message, message.GetType(), context => context.MessageId = id, Ct);
        return id;
    }

    private async Task<PostAudio> ReadyAsync(Guid post)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<PostsDbContext>().PostAudios.AsNoTracking()
                    .SingleOrDefaultAsync(a => a.PostId == post && a.Status == PostAudioStatus.Ready, Ct) is { } ready)
                {
                    return ready;
                }
            }

            await Task.Delay(200, deadline.Token);
        }
    }

    // Waits until the Posts module has handled the message (its inbox, ADR-0005).
    private async Task ConsumedAsync(Guid messageId)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Set<MassTransit.EntityFrameworkCoreIntegration.InboxState>()
                    .AnyAsync(i => i.MessageId == messageId && i.Consumed != null, Ct))
                {
                    return;
                }
            }

            await Task.Delay(100, deadline.Token);
        }
    }
}
