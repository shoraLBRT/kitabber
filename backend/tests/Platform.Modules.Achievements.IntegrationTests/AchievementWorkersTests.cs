using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Achievements.IntegrationTests;

/// <summary>
/// E16-14 (ADR-0260): the real workers host (in-memory bus) counts contributions from the other modules' events and
/// gives the achievements their rules earn — once, however often an event comes; a deleted account loses them.
/// </summary>
public sealed class AchievementWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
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
                await scope.ServiceProvider.GetRequiredService<AchievementsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<Blogs.BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<Notifications.NotificationsDbContext>().Database.MigrateAsync(Ct);
                // The writer of a notification asks the black list first (ADR-0092).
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
    public async Task TheFirstPostEarnsTheFirstArticleOnceHoweverOftenItIsAnnounced()
    {
        var author = Id(1);
        var post = Id(2);
        var bus = _host.Services.GetRequiredService<IBus>();

        await bus.Publish(new PostPublished(post, Id(3), author, _now), Ct);
        await WaitForAsync(author, ["first-post"]);
        // The same post again, under a new message id (a republish or a replay), counts nothing.
        await bus.Publish(new PostPublished(post, Id(3), author, _now.AddMinutes(5)), Ct);
        await bus.Publish(new CommentPosted(Id(4), post, author, author, null, null, [], _now), Ct);
        await WaitForAsync(author, ["first-comment", "first-post"]);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AchievementsDbContext>();
        Assert.Equal(
            1, await db.Contributions.CountAsync(c => c.AccountId == author && c.Metric == AchievementMetric.PostsPublished, Ct));
        var first = await db.Awards.AsNoTracking().SingleAsync(w => w.AccountId == author && w.AchievementKey == "first-post", Ct);
        Assert.Equal(_now, first.AwardedAt);
    }

    [Fact]
    public async Task TheTenthPostEarnsTheSeriesAndTheSameCountOfSubscribersEarnsNothingForATopic()
    {
        var author = Id(10);
        var bus = _host.Services.GetRequiredService<IBus>();
        for (var i = 0; i < 10; i++)
        {
            await bus.Publish(new PostPublished(Id(100 + i), Id(11), author, _now.AddMinutes(i)), Ct);
        }

        await WaitForAsync(author, ["first-post", "posts-10"]);

        var topicOwner = Id(20);
        await bus.Publish(new BlogSubscribed(Id(21), BlogKind.Topic, topicOwner, Id(22), _now), Ct);
        await bus.Publish(new BlogSubscribed(Id(23), BlogKind.Personal, topicOwner, topicOwner, _now), Ct);
        await bus.Publish(new BlogSubscribed(Id(23), BlogKind.Personal, topicOwner, Id(24), _now), Ct);
        await WaitForAsync(topicOwner, ["first-subscriber"]);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AchievementsDbContext>();
        Assert.Equal(1, await db.Contributions.CountAsync(c => c.AccountId == topicOwner, Ct));
    }

    [Fact]
    public async Task AChangedThresholdTakesNothingAwayAndIsCaughtUpByTheNextContribution()
    {
        var holder = Id(40);
        var late = Id(41);
        var bus = _host.Services.GetRequiredService<IBus>();
        await EditAsync("posts-10", threshold: 2, enabled: true);
        await bus.Publish(new PostPublished(Id(42), Id(43), holder, _now), Ct);
        await bus.Publish(new PostPublished(Id(44), Id(43), holder, _now), Ct);
        await WaitForAsync(holder, ["first-post", "posts-10"]);

        // Raised: the holder keeps it, and two posts are not enough for anybody else.
        await EditAsync("posts-10", threshold: 3, enabled: true);
        await bus.Publish(new PostPublished(Id(45), Id(46), late, _now), Ct);
        await bus.Publish(new PostPublished(Id(47), Id(46), late, _now), Ct);
        await WaitForCountAsync(late, 2);
        await WaitForAsync(late, ["first-post"]);

        // Turned off: nothing is given past the threshold, and the holder still has it.
        await EditAsync("posts-10", threshold: 1, enabled: false);
        await bus.Publish(new PostPublished(Id(48), Id(46), late, _now), Ct);
        await WaitForCountAsync(late, 3);
        await WaitForAsync(late, ["first-post"]);
        await WaitForAsync(holder, ["first-post", "posts-10"]);

        // Lowered and on again: those past it get it with their next post, not at the moment of the edit.
        await EditAsync("posts-10", threshold: 2, enabled: true);
        await WaitForAsync(late, ["first-post"]);
        await bus.Publish(new PostPublished(Id(49), Id(46), late, _now), Ct);
        await WaitForAsync(late, ["first-post", "posts-10"]);
    }

    // E16-14c (ADR-0260): the award leaves through the module's outbox and the Notifications module tells the person, once
    // per achievement; the name stays as it was when the achievement was given.
    [Fact]
    public async Task ANewAchievementIsNotifiedOnceUnderItsNameAtThatMoment()
    {
        var author = Id(50);
        var post = Id(51);
        var bus = _host.Services.GetRequiredService<IBus>();
        await EditAsync("posts-10", threshold: 2, enabled: true);
        await bus.Publish(new PostPublished(post, Id(52), author, _now), Ct);
        await WaitForNotificationsAsync(author, ["Первая статья"]);

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AchievementsDbContext>().Achievements
                .Where(a => a.Key == "first-post")
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.Title, "Дебют"), Ct);
        }

        await bus.Publish(new PostPublished(post, Id(52), author, _now.AddMinutes(1)), Ct);
        await bus.Publish(new PostPublished(Id(53), Id(52), author, _now.AddMinutes(2)), Ct);

        await WaitForNotificationsAsync(author, ["Первая статья", "Серия публикаций"]);
    }

    [Fact]
    public async Task ADeletedAccountLosesItsAchievements()
    {
        var gone = Id(30);
        var other = Id(31);
        var bus = _host.Services.GetRequiredService<IBus>();
        await bus.Publish(new PostPublished(Id(32), Id(33), gone, _now), Ct);
        await bus.Publish(new PostPublished(Id(34), Id(35), other, _now), Ct);
        await WaitForAsync(gone, ["first-post"]);
        await WaitForAsync(other, ["first-post"]);

        await bus.Publish(new AccountDeleted(gone, _now.AddDays(1)), Ct);

        await WaitForAsync(gone, []);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AchievementsDbContext>();
        Assert.False(await db.Contributions.AnyAsync(c => c.AccountId == gone, Ct));
        Assert.True(await db.Awards.AnyAsync(w => w.AccountId == other, Ct));
    }

    private static Guid Id(int n) => Guid.CreateVersion7(_now.AddSeconds(-n));

    private async Task EditAsync(string key, int threshold, bool enabled)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AchievementsDbContext>().Achievements
            .Where(a => a.Key == key)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Threshold, threshold).SetProperty(a => a.Enabled, enabled), Ct);
    }

    private async Task WaitForNotificationsAsync(Guid account, string[] expected)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var titles = await scope.ServiceProvider.GetRequiredService<Notifications.NotificationsDbContext>()
                    .Notifications.AsNoTracking()
                    .Where(n => n.RecipientAccountId == account
                        && n.Type == Notifications.NotificationType.AchievementAwarded)
                    .OrderBy(n => n.CreatedAt)
                    .Select(n => n.Achievement)
                    .ToListAsync(Ct);
                if (titles.SequenceEqual(expected, StringComparer.Ordinal))
                {
                    return;
                }

                Assert.True(
                    DateTime.UtcNow < deadline,
                    $"{account} was told of [{string.Join(", ", titles)}], not [{string.Join(", ", expected)}]");
            }

            await Task.Delay(100, Ct);
        }
    }

    private async Task WaitForCountAsync(Guid account, int expected)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AchievementsDbContext>();
                var count = await db.Contributions.CountAsync(c => c.AccountId == account, Ct);
                if (count == expected)
                {
                    return;
                }

                Assert.True(DateTime.UtcNow < deadline, $"{account} has {count} contributions, not {expected}");
            }

            await Task.Delay(100, Ct);
        }
    }

    private async Task WaitForAsync(Guid account, string[] expected)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AchievementsDbContext>();
                var keys = await db.Awards.AsNoTracking()
                    .Where(w => w.AccountId == account)
                    .Select(w => w.AchievementKey)
                    .OrderBy(k => k)
                    .ToListAsync(Ct);
                if (keys.SequenceEqual(expected, StringComparer.Ordinal))
                {
                    return;
                }

                Assert.True(
                    DateTime.UtcNow < deadline,
                    $"{account} holds [{string.Join(", ", keys)}], not [{string.Join(", ", expected)}], after {_timeout.TotalSeconds:0}s");
            }

            await Task.Delay(100, Ct);
        }
    }
}
