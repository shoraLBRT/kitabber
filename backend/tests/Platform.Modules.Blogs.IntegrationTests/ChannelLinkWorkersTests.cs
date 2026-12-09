using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Blogs.Channels;
using Platform.Telegram.Contracts;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E19-03 (FR-TG-1, ADR-0238): the real workers host (in-memory bus) reads the gateway's event of a channel's post and
/// notes the channel on the request whose code the post names.
/// </summary>
public sealed class ChannelLinkWorkersTests(PostgresFixture postgres) : IAsyncLifetime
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
    public async Task APostOfAChannelWithTheCodeIsNotedOnTheRequest()
    {
        var at = DateTimeOffset.UtcNow;
        var blog = Subsite.CreatePersonal(Guid.CreateVersion7(), at);
        ChannelLinkRequest request;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            db.Subsites.Add(blog);
            await db.SaveChangesAsync(Ct);
            request = await scope.ServiceProvider.GetRequiredService<ChannelLinks>()
                .RequestAsync(blog.Id, blog.OwnerAccountId!.Value, Ct);
        }

        await _host.Services.GetRequiredService<IBus>().Publish(
            new TelegramMessageReceived
            {
                UpdateId = 1,
                ReceivedAt = at,
                Chat = new TelegramChat(-1001234, TelegramChatKind.Channel, "Канал автора", "author"),
                MessageId = 7,
                SentAt = at,
                Text = $"Код привязки: {request.Code}",
            },
            Ct);

        var deadline = DateTime.UtcNow + _timeout;
        ChannelLinkRequest? seen = null;
        while (seen?.Channel is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "The code was not noted on the request.");
            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
            await using var scope = _host.Services.CreateAsyncScope();
            seen = await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().ChannelLinkRequests.AsNoTracking()
                .SingleAsync(r => r.SubsiteId == blog.Id, Ct);
        }

        Assert.Equal("-1001234", seen.Channel);
        Assert.Equal("Канал автора", seen.ChannelTitle);
        Assert.Equal("https://t.me/author", seen.ChannelUrl);
    }
}
