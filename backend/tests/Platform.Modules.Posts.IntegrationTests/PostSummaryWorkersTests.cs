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
/// E17-11 (ADR-0271): the real workers host with the fake provider. <see cref="PostChanged"/> of a long published post,
/// as the API publishes it through the outbox, reaches the module's consumer through its inbox, and the pass writes the
/// summary a moment later; a short post gets none. Publishing itself never waits for it.
/// </summary>
public sealed class PostSummaryWorkersTests(PostgresFixture postgres) : IAsyncLifetime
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
                "--Mail:Provider", "InMemory", $"--{PostSummarySettings.ProviderKey}", "Fake",
                $"--{PostSummarySettings.MinLengthKey}", "300", $"--{PostSummarySettings.IntervalSecondsKey}", "1",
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
    public async Task TheEventOfALongPostLeadsToItsSummaryAndAShortPostGetsNone()
    {
        var text = "Огород осенью: первое предложение. Второе предложение о деле. "
            + string.Join(' ', Enumerable.Repeat("Ещё одно предложение, чтобы текст был длинным.", 10));
        var longPost = await SavePostAsync(text);
        var shortPost = await SavePostAsync("Поливаем вечером.");

        await ConsumedAsync(await PublishAsync(new PostChanged(shortPost, DateTimeOffset.UtcNow)));
        await ConsumedAsync(await PublishAsync(new PostChanged(longPost, DateTimeOffset.UtcNow)));

        var summary = await ReadyAsync(longPost);
        Assert.StartsWith("Огород осенью: первое предложение.", summary.Text, StringComparison.Ordinal);
        Assert.Equal("fake", summary.Provider);
        await using var scope = _host.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<PostsDbContext>().PostSummaries
            .AnyAsync(s => s.PostId == shortPost, Ct));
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

    private async Task<AutoSummary> ReadyAsync(Guid post)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(_timeout);
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<PostsDbContext>().PostSummaries.AsNoTracking()
                    .SingleOrDefaultAsync(s => s.PostId == post && s.Status == PostSummaryStatus.Ready, Ct) is { } ready)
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
