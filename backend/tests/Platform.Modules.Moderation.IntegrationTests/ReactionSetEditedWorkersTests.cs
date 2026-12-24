using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Achievements.Contracts;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Reactions.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-13 (ADR-0189): the real workers host (in-memory bus) receives an administrator's edit of the directory of
/// reactions, of a rule of the achievements (E16-14b, ADR-0260) or of the stop list of topic names (E15-12b, ADR-0176),
/// and writes it into the moderators' journal.
/// </summary>
public sealed class ReactionSetEditedWorkersTests(PostgresFixture postgres) : IAsyncLifetime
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
                await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Database.MigrateAsync(Ct);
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
    public async Task AnEditOfTheDirectoryIsJournaled()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = Guid.CreateVersion7(now);
        await _host.Services.GetRequiredService<IBus>()
            .Publish(new ReactionSetEdited("like", admin, "название «Нравится» → «Класс»", now), Ct);

        var line = await SingleLineAsync();
        Assert.Equal(
            (admin, "reactions", "like: название «Нравится» → «Класс»"),
            (line.ActorAccountId, line.Reason, line.Note));
    }

    [Fact]
    public async Task AnEditOfAnAchievementRuleIsJournaled()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = Guid.CreateVersion7(now);
        await _host.Services.GetRequiredService<IBus>()
            .Publish(new AchievementRuleEdited("posts-10", admin, "порог 10 → 20", now), Ct);

        var line = await SingleLineAsync();
        Assert.Equal((admin, "achievements", "posts-10: порог 10 → 20"), (line.ActorAccountId, line.Reason, line.Note));
    }

    [Fact]
    public async Task AnEditOfTheStopListOfTopicNamesIsJournaled()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = Guid.CreateVersion7(now);
        await _host.Services.GetRequiredService<IBus>()
            .Publish(new TopicStopWordEdited("казино", admin, "добавлено", now), Ct);

        var line = await SingleLineAsync();
        Assert.Equal((admin, "topic_stop_words", "казино: добавлено"), (line.ActorAccountId, line.Reason, line.Note));
    }

    private async Task<JournalEntry> SingleLineAsync()
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var lines = await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Journal.AsNoTracking()
                .Where(e => e.Kind == JournalEntry.DictionaryEntryKind)
                .ToListAsync(Ct);
            if (lines.Count > 0)
            {
                return Assert.Single(lines);
            }

            Assert.True(DateTime.UtcNow < deadline, $"the edit was not journaled after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
