using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media.Gifs;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Media.IntegrationTests.Gifs;

/// <summary>
/// E06-11 (FR-ID-5, ADR-0162): the favourite GIFs of a deleted account are erased. The real workers host (in-memory
/// bus) receives account.deleted and removes that account's favourites; those of others stay.
/// </summary>
public sealed class GifFavouriteErasureTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        _host = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Mail:Provider", "InMemory",
                $"--ConnectionStrings:Platform={database}"]).Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.MigrateAsync(Ct);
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
    public async Task ADeletedAccountLosesItsFavouriteGifs()
    {
        var deletedAt = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var account = Guid.CreateVersion7(deletedAt.AddDays(-30));
        var other = Guid.CreateVersion7(deletedAt.AddDays(-20));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            db.GifFavourites.AddRange(Favourite(account, "fake-1", deletedAt), Favourite(account, "fake-2", deletedAt), Favourite(other, "fake-1", deletedAt));
            await db.SaveChangesAsync(Ct);
        }

        await _host.Services.GetRequiredService<IBus>().Publish(new AccountDeleted(account, deletedAt), Ct);

        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var owners = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().GifFavourites.AsNoTracking()
                .Select(f => f.OwnerAccountId).ToListAsync(Ct);
            if (owners.Count == 1)
            {
                Assert.Equal([other], owners);
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"the favourites of {account} are still there after {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }

    private static GifFavourite Favourite(Guid owner, string gifId, DateTimeOffset at) => new()
    {
        Id = Guid.CreateVersion7(at),
        OwnerAccountId = owner,
        GifId = gifId,
        Title = gifId,
        PreviewUrl = $"https://{FakeGifProvider.MediaHost}/{gifId}/tiny.gif",
        OriginalUrl = $"https://{FakeGifProvider.MediaHost}/{gifId}/full.gif",
        Width = 480,
        Height = 270,
        AddedAt = at,
    };
}
