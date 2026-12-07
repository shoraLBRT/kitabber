using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E14-04 (ADR-0206): the real workers host recalculates the rating of blogs by itself — when it starts and again on
/// the schedule <c>Posts:BlogRating:IntervalSeconds</c> — without the posts moderation keeps out of the feeds (#589).
/// </summary>
public sealed class BlogRatingWorkersTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private readonly Guid _first = Guid.CreateVersion7();
    private readonly Guid _second = Guid.CreateVersion7();
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        _host = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Mail:Provider", "InMemory",
                $"--{PostsSettings.BlogRatingIntervalSecondsKey}", "1", $"--ConnectionStrings:Platform={database}"]).Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Database.MigrateAsync(Ct);
            }

            await PublishAsync(_first, 5);
            await _host.StartAsync(Ct);
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }

    [Fact]
    public async Task TheWorkersRecalculateTheRatingOnTheSchedule()
    {
        await EventuallyAsync([_first]);

        await PublishAsync(_second, 9);

        await EventuallyAsync([_second, _first]);
    }

    [Fact]
    public async Task TheWorkersLeaveOutThePostsModerationKeepsOutOfTheFeeds()
    {
        Guid[] hidden = [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()];
        string[] kinds = [ModerationMarks.AntispamHold, SanctionKinds.LegalBlock, SanctionKinds.FeedExclusion];
        foreach (var (index, kind) in kinds.Index())
        {
            var post = await PublishAsync(hidden[index], 40 - index);
            await ModerationMarks.PutAsync(_host.Services, kind, post, DateTimeOffset.UtcNow, Ct);
        }

        // The place of the second author shows that a pass ran after the marks.
        await PublishAsync(_second, 9);
        await EventuallyAsync([_second, _first]);

        await ModerationMarks.LiftAllAsync(_host.Services, DateTimeOffset.UtcNow, Ct);
        await EventuallyAsync([.. hidden, _second, _first]);
    }

    private async Task<Guid> PublishAsync(Guid author, int rating)
    {
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        var post = Post.CreateDraft(author, Guid.CreateVersion7(), "Заголовок", """{"blocks":[]}""", now);
        post.Publish(now);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        db.Posts.Add(post);
        db.Hotness.Add(PostHotness.Compute(
            post.Id, now, new HotnessInputs(rating, 0, 0), HotnessCoefficients.Default, now));
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private async Task EventuallyAsync(Guid[] places)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var stored = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().BlogRatings.AsNoTracking()
                    .Where(r => r.Period == BlogRatingPeriods.Week).OrderBy(r => r.Place).Select(r => r.AccountId)
                    .ToListAsync(Ct);
                if (stored.SequenceEqual(places))
                {
                    return;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the rating was not recalculated after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
