using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Reactions.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-13 (ADR-0189): the real workers host (in-memory bus) receives an administrator's edit of the directory of
/// reactions and writes it into the moderators' journal.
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
        var bus = _host.Services.GetRequiredService<IBus>();
        await bus.Publish(new ReactionSetEdited("like", admin, "название «Нравится» → «Класс»", now), Ct);

        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var lines = await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Journal.AsNoTracking()
                .Where(e => e.Kind == JournalEntry.DictionaryEntryKind)
                .ToListAsync(Ct);
            if (lines.Count > 0)
            {
                var line = Assert.Single(lines);
                Assert.Equal(
                    (admin, "reactions", "like: название «Нравится» → «Класс»"),
                    (line.ActorAccountId, line.Reason, line.Note));
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"the edit was not journaled after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
