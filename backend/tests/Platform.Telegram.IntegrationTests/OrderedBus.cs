using System.Collections.Concurrent;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Telegram.Bridge;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.IntegrationTests;

/// <summary>A bus of the core that notes the posts in the order the bridge publishes them, or refuses them all.</summary>
internal sealed class OrderedBus
{
    private readonly ConcurrentQueue<int> _posts = new();
    private int _attempts;

    public bool Broken { get; init; }

    public int Attempts => _attempts;

    public IReadOnlyList<int> Posts => [.. _posts];

    /// <summary>The bridge of the workers between this bus and the gateway's queues.</summary>
    public IHost Bridge(string connection)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { [TelegramBridgeSettings.ConnectionKey] = connection });
        builder.Services.AddTelegramBridge(builder.Configuration);
        builder.Services.AddMassTransit(bus => bus.UsingInMemory((_, cfg) =>
            cfg.ConfigurePublish(publish => publish.UseExecute(Note))));
        return builder.Build();
    }

    private void Note(PublishContext context)
    {
        Interlocked.Increment(ref _attempts);
        if (Broken)
        {
            throw new InvalidOperationException("the core's broker is away");
        }

        if (context is PublishContext<TelegramMessageReceived> post)
        {
            _posts.Enqueue(post.Message.MessageId);
        }
    }
}
