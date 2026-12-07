using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Platform.Configuration;
using Platform.Mail;
using Platform.Modules.Blogs;
using Platform.Modules.Comments;
using Platform.Modules.Identity;
using Platform.Modules.Moderation;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Posts;
using Platform.Modules.Preferences;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Testing.Time;
using Platform.Workers;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// The real workers host for the notification mails (E12-07, ADR-0213): every module they ask over one database, the
/// in-memory bus and mail, the clock of the test. The passes are run by the test, unless it asks for the schedule.
/// </summary>
internal sealed class NotificationMailHost : IAsyncDisposable
{
    public const string Site = "https://example.test";

    /// <summary>The key of the unsubscribe links in the tests (E12-08, ADR-0214).</summary>
    public const string UnsubscribeKey = "test-unsubscribe-key-test-unsubscribe-key";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private readonly IHost _host;

    private NotificationMailHost(IHost host, FakeTimeProvider clock)
    {
        _host = host;
        Clock = clock;
    }

    public FakeTimeProvider Clock { get; }

    public IServiceProvider Services => _host.Services;

    public IReadOnlyCollection<SendEmail> Sent => [.. _host.Services.GetRequiredService<InMemoryEmailSender>().Sent];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<NotificationMailHost> StartAsync(
        PostgresFixture postgres, DateTimeOffset now, bool schedule = false, string? site = Site)
    {
        var clock = TestClock.Create(now);
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Mail:Provider", "InMemory",
                $"--{NotificationMailSettings.SiteUrlKey}={site}",
                $"--{UnsubscribeTokens.KeyKey}={UnsubscribeKey}",
                $"--{NotificationMailSettings.IntervalKey}={(schedule ? 60 : 0)}",
                $"--ConnectionStrings:Platform={await postgres.CreateDatabaseAsync()}"]);
        builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
        var host = new NotificationMailHost(builder.Build(), clock);
        await HostStartGate.RunAsync(async () =>
        {
            await host.MigrateAsync<IdentityDbContext>();
            await host.MigrateAsync<BlogsDbContext>();
            await host.MigrateAsync<PostsDbContext>();
            await host.MigrateAsync<CommentsDbContext>();
            await host.MigrateAsync<PreferencesDbContext>();
            await host.MigrateAsync<ModerationDbContext>();
            await host.MigrateAsync<NotificationsDbContext>();
            await host._host.StartAsync(Ct);
        }, Ct);
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }

    /// <summary>Runs a pass; how many letters it wrote.</summary>
    public Task<int> PassAsync() => _host.Services.GetRequiredService<NotificationMailPass>().RunAsync(Ct);

    public async Task UseAsync<TContext>(Func<TContext, Task> act)
        where TContext : DbContext
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        await act(db);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>An account with a personal blog and, when <paramref name="email"/> is given, a confirmed address.</summary>
    public async Task<Guid> PersonAsync(string name, string? email = null)
    {
        var account = Account.Create(Clock);
        if (email is not null)
        {
            account.ConfirmEmail(email, email, Clock.GetUtcNow());
        }

        await UseAsync<IdentityDbContext>(db => db.Accounts.AddAsync(account, Ct).AsTask());
        var blog = Subsite.CreatePersonal(account.Id, Clock.GetUtcNow());
        blog.Rename(name);
        await UseAsync<BlogsDbContext>(db => db.Subsites.AddAsync(blog, Ct).AsTask());
        return account.Id;
    }

    public async Task<Guid> PostAsync(Guid author, string? title, int rating = 0, Guid? blog = null)
    {
        var now = Clock.GetUtcNow();
        var post = Post.CreateDraft(author, blog ?? Guid.CreateVersion7(), title, """{"blocks":[]}""", now);
        post.Publish(now);
        await UseAsync<PostsDbContext>(async db =>
        {
            db.Posts.Add(post);
            db.Hotness.Add(PostHotness.Compute(post.Id, now, new HotnessInputs(rating, 0, 0), HotnessCoefficients.Default, now));
            await Task.CompletedTask;
        });
        return post.Id;
    }

    public Task ChooseAsync(Guid account, NotificationEvent row, NotificationChannel channel, bool enabled) =>
        UseAsync<NotificationsDbContext>(async db =>
        {
            await db.Choices.Where(c => c.AccountId == account && c.Event == row && c.Channel == channel).ExecuteDeleteAsync(Ct);
            db.Choices.Add(new NotificationChoice
            {
                AccountId = account,
                Event = row,
                Channel = channel,
                Enabled = enabled,
                UpdatedAt = Clock.GetUtcNow(),
            });
        });

    /// <summary>Publishes the event and waits until the consumer of the Notifications schema has marked it consumed.</summary>
    public async Task PublishAsync<T>(T message)
        where T : class
    {
        var messageId = NewId.NextGuid();
        await _host.Services.GetRequiredService<IBus>().Publish(message, c => c.MessageId = messageId, Ct);
        await EventuallyAsync(async () =>
        {
            await using var scope = _host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Set<InboxState>()
                .AnyAsync(i => i.MessageId == messageId && i.Consumed != null, Ct);
        });
    }

    public async Task<List<SendEmail>> DeliveredAsync(int count)
    {
        await EventuallyAsync(() => Task.FromResult(Sent.Count >= count));
        Assert.Equal(count, Sent.Count);
        return [.. Sent];
    }

    public static async Task EventuallyAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (!await done())
        {
            Assert.True(DateTime.UtcNow < deadline, $"nothing happened in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    private async Task MigrateAsync<TContext>()
        where TContext : DbContext
    {
        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TContext>().Database.MigrateAsync(Ct);
    }
}
