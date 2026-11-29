using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Polls.IntegrationTests;

/// <summary>
/// E05-16 (FR-ID-5, ADR-0087, ADR-0146): the votes of a deleted account are erased. The real workers host (in-memory
/// bus) receives account.deleted and removes the account's ballots and their choices; the votes of others stay.
/// </summary>
public sealed class AccountDeletedErasureTests(PostgresFixture postgres) : IAsyncLifetime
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
                await scope.ServiceProvider.GetRequiredService<PollsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<Blogs.BlogsDbContext>().Database.MigrateAsync(Ct);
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
    public async Task DeletedAccountLosesItsVotes()
    {
        var deletedAt = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var account = Guid.CreateVersion7(deletedAt.AddDays(-30));
        var other = Guid.CreateVersion7(deletedAt.AddDays(-20));
        var pollId = Guid.CreateVersion7(deletedAt.AddDays(-10));
        var option = Guid.CreateVersion7(deletedAt.AddDays(-10));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PollsDbContext>();
            db.Polls.Add(new Poll
            {
                Id = pollId,
                PostId = Guid.CreateVersion7(deletedAt.AddDays(-10)),
                AuthorAccountId = other,
                Question = "?",
                CreatedAt = deletedAt.AddDays(-10),
                Options = [new PollOption { Id = option, PollId = pollId, Position = 0, Text = "Да" }],
            });
            db.Ballots.AddRange(Ballot(pollId, option, account, deletedAt), Ballot(pollId, option, other, deletedAt));
            await db.SaveChangesAsync(Ct);
        }

        await _host.Services.GetRequiredService<IBus>().Publish(new AccountDeleted(account, deletedAt), Ct);

        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PollsDbContext>();
            var voters = await db.Ballots.AsNoTracking().Select(b => b.AccountId).ToListAsync(Ct);
            if (voters.Count == 1)
            {
                Assert.Equal([other], voters);
                Assert.Equal([other], await db.BallotChoices.AsNoTracking().Select(c => c.AccountId).ToListAsync(Ct));
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"the votes of {account} are still there after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    private static Ballot Ballot(Guid poll, Guid option, Guid account, DateTimeOffset at) => new()
    {
        PollId = poll,
        AccountId = account,
        VotedAt = at,
        Choices = [new BallotChoice { PollId = poll, AccountId = account, OptionId = option, VotedAt = at }],
    };
}
