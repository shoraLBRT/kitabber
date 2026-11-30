using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E03-11 (FR-ID-5, ADR-0180): the real workers host (in-memory bus) hides the personal blog of a frozen account, shows
/// it again when it is unfrozen, and on account.deleted erases its profile, its subscriptions both ways and the nicknames
/// it gave up, leaving the blogs of other accounts as they were.
/// </summary>
public sealed class AccountLifecycleWorkersTests(PostgresFixture postgres) : IAsyncLifetime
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
    public async Task FreezingHidesTheBlogAndDeletionErasesItsProfile()
    {
        var at = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var account = Guid.CreateVersion7(at.AddDays(-30));
        var reader = Guid.CreateVersion7(at.AddDays(-20));
        var blog = Personal(account, "Уходящий", at);
        var other = Personal(reader, "Остающийся", at);
        var former = $"old{Guid.NewGuid():N}"[..20];
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            db.Subsites.AddRange(blog, other);
            db.Subscriptions.AddRange(
                Subscriptions.Subscription.Create(reader, blog.Id, at),
                Subscriptions.Subscription.Create(account, other.Id, at));
            db.FormerNicknames.Add(new FormerNickname { Nickname = former, SubsiteId = blog.Id, ReleasedAt = at });
            await db.SaveChangesAsync(Ct);
        }

        var bus = _host.Services.GetRequiredService<IBus>();
        await bus.Publish(new AccountFrozen(account, at), Ct);
        await UntilAsync(blog.Id, b => b.FrozenAt == at);

        await bus.Publish(new AccountUnfrozen(account, at.AddMinutes(1)), Ct);
        await UntilAsync(blog.Id, b => b.FrozenAt == null);

        // A freeze older than the unfreeze, delivered late by its own queue, changes nothing.
        await bus.Publish(new AccountFrozen(account, at.AddSeconds(30)), Ct);
        await bus.Publish(new AccountDeleted(account, at.AddDays(30)) { Content = AccountContentFates.Delete }, Ct);
        var erased = await UntilAsync(blog.Id, b => b.ErasedAt != null);

        Assert.Null(erased.Name);
        Assert.Null(erased.Nickname);
        Assert.Null(erased.FrozenAt);
        await using var check = _host.Services.CreateAsyncScope();
        var stored = check.ServiceProvider.GetRequiredService<BlogsDbContext>();
        Assert.False(await stored.Subscriptions.AnyAsync(s => s.AccountId == account || s.SubsiteId == blog.Id, Ct));
        Assert.False(await stored.FormerNicknames.AnyAsync(f => f.Nickname == former, Ct));
        var kept = await stored.Subsites.AsNoTracking().SingleAsync(s => s.Id == other.Id, Ct);
        Assert.Equal("Остающийся", kept.Name);
        Assert.Null(kept.ErasedAt);
    }

    private static Subsite Personal(Guid owner, string name, DateTimeOffset at)
    {
        var blog = Subsite.CreatePersonal(owner, at);
        blog.Rename(name);
        blog.SetNickname($"p{Guid.NewGuid():N}"[..20]);
        return blog;
    }

    private async Task<Subsite> UntilAsync(Guid blogId, Func<Subsite, bool> condition)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var blog = await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Subsites.AsNoTracking()
                    .SingleAsync(s => s.Id == blogId, Ct);
                if (condition(blog))
                {
                    return blog;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the blog {blogId} did not change in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}

