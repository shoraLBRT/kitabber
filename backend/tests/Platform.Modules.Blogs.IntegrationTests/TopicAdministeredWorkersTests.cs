using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Moderation;
using Platform.Modules.Notifications;
using Platform.Modules.Posts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E15-12 (ADR-0176): the real workers host (in-memory bus) receives a merge of topics and moves the merged topic's
/// posts into the other one, writes the action into the moderators' journal and tells the merged topic's owner.
/// </summary>
public sealed class TopicAdministeredWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        _host = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory", "--Media:Storage:Provider", "InMemory",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]).Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<Preferences.PreferencesDbContext>().Database.MigrateAsync(Ct);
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
    public async Task AMergeMovesThePostsJournalsAndNotifiesTheOwner()
    {
        var now = DateTimeOffset.UtcNow;
        var owner = Guid.CreateVersion7(now);
        var admin = Guid.CreateVersion7(now.AddSeconds(1));
        var author = Guid.CreateVersion7(now.AddSeconds(2));
        var from = Guid.CreateVersion7(now.AddSeconds(3));
        var into = Guid.CreateVersion7(now.AddSeconds(4));
        var post = Post.CreateDraft(author, from, "В теме", """{"blocks":[]}""", now);
        var elsewhere = Post.CreateDraft(author, Guid.CreateVersion7(now.AddSeconds(5)), "Не в теме", """{"blocks":[]}""", now);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            db.Posts.AddRange(post, elsewhere);
            await db.SaveChangesAsync(Ct);
        }

        var merged = new TopicAdministered(from, TopicAdminActions.Merge, admin, owner, null, into, "«A» → «B»", now);
        var bus = _host.Services.GetRequiredService<IBus>();
        await bus.Publish(merged, Ct);

        await EventuallyAsync(async services =>
            await services.GetRequiredService<PostsDbContext>().Posts.AsNoTracking()
                .AnyAsync(p => p.Id == post.Id && p.BlogId == into, Ct)
            && await services.GetRequiredService<ModerationDbContext>().Journal.AsNoTracking()
                .AnyAsync(e => e.TopicId == from && e.Kind == TopicAdminActions.Merge && e.ActorAccountId == admin, Ct)
            && await services.GetRequiredService<NotificationsDbContext>().Notifications.AsNoTracking()
                .AnyAsync(n => n.RecipientAccountId == owner && n.Type == NotificationType.TopicMerged && n.BlogId == into, Ct));

        await using var check = _host.Services.CreateAsyncScope();
        var stored = check.ServiceProvider.GetRequiredService<PostsDbContext>();
        var other = await stored.Posts.AsNoTracking().SingleAsync(p => p.Id == elsewhere.Id, Ct);
        Assert.Equal(elsewhere.BlogId, other.BlogId);
    }

    private async Task EventuallyAsync(Func<IServiceProvider, Task<bool>> done)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await done(scope.ServiceProvider))
                {
                    return;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the merge was not handled after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
