using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Moderation;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E09-13 (ADR-0184): the real workers host (in-memory bus) receives a thread the post's author deleted, writes it into
/// the moderators' journal and tells each author of the deleted comments.
/// </summary>
public sealed class CommentThreadDeletedWorkersTests(PostgresFixture postgres) : IAsyncLifetime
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
                await scope.ServiceProvider.GetRequiredService<Blogs.BlogsDbContext>().Database.MigrateAsync(Ct);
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
    public async Task ADeletedThreadIsJournaledAndItsAuthorsAreNotified()
    {
        var now = DateTimeOffset.UtcNow;
        var postAuthor = Guid.CreateVersion7(now);
        var first = Guid.CreateVersion7(now.AddSeconds(1));
        var second = Guid.CreateVersion7(now.AddSeconds(2));
        var post = Guid.CreateVersion7(now.AddSeconds(3));
        var comment = Guid.CreateVersion7(now.AddSeconds(4));
        var deleted = new CommentThreadDeleted(comment, post, postAuthor, [first, second], 3, now);
        var bus = _host.Services.GetRequiredService<IBus>();
        await bus.Publish(deleted, Ct);

        await EventuallyAsync(async services =>
            await services.GetRequiredService<ModerationDbContext>().Journal.AsNoTracking()
                .AnyAsync(e => e.SanctionId == comment && e.Kind == JournalEntry.CommentThreadKind, Ct)
            && await services.GetRequiredService<NotificationsDbContext>().Notifications.AsNoTracking()
                .CountAsync(n => n.Type == NotificationType.CommentThreadDeleted && n.PostId == post, Ct) == 2);

        await using var scope = _host.Services.CreateAsyncScope();
        var line = await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Journal.AsNoTracking()
            .SingleAsync(e => e.SanctionId == comment, Ct);
        Assert.Equal(
            (postAuthor, postAuthor, post, "комментариев: 3"),
            (line.ActorAccountId, line.AuthorAccountId, line.PostId, line.Note));
        var recipients = await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Notifications
            .AsNoTracking()
            .Where(n => n.Type == NotificationType.CommentThreadDeleted)
            .Select(n => new { n.RecipientAccountId, n.ActorAccountId })
            .ToListAsync(Ct);
        Assert.Equal(new[] { first, second }.Order(), recipients.Select(r => r.RecipientAccountId).Order());
        Assert.All(recipients, r => Assert.Equal(postAuthor, r.ActorAccountId));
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

            Assert.True(DateTime.UtcNow < deadline, $"the thread was not handled after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
