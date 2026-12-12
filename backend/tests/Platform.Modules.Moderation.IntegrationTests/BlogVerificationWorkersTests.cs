using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E16-09 (ADR-0259): the real workers host (in-memory bus) receives a mark of authenticity put and taken by an
/// administrator and writes both into the moderators' journal.
/// </summary>
public sealed class BlogVerificationWorkersTests(PostgresFixture postgres) : IAsyncLifetime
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
    public async Task AMarkPutAndTakenIsJournaledWithTheGrounds()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = Guid.CreateVersion7(now);
        var owner = Guid.CreateVersion7(now.AddSeconds(1));
        var blog = Guid.CreateVersion7(now.AddSeconds(2));
        var bus = _host.Services.GetRequiredService<IBus>();
        await bus.Publish(new BlogVerificationChanged(blog, owner, true, admin, "Официальный блог издательства", now), Ct);
        await bus.Publish(new BlogVerificationChanged(blog, owner, false, admin, null, now.AddMinutes(1)), Ct);

        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var lines = await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Journal.AsNoTracking()
                .Where(e => e.Kind == BlogVerificationChanged.JournalKind)
                .OrderBy(e => e.At)
                .ToListAsync(Ct);
            if (lines.Count == 2)
            {
                Assert.Equal(
                    [
                        (JournalAction.Applied, admin, owner, "Официальный блог издательства"),
                        (JournalAction.Lifted, admin, owner, (string?)null),
                    ],
                    lines.Select(l => (l.Action, l.ActorAccountId, l.AuthorAccountId, l.Note)));
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"the marks were not journaled after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
