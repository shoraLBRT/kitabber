using MassTransit;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// The whole gateway for the tests of the core's modules: no queue and no second host. It publishes the events of the
/// recorded scenarios on the core's bus, as the bridge does, and answers the commands at once.
/// </summary>
public sealed class FakeTelegramGateway(IPublishEndpoint publish, TimeProvider time) : ITelegramGateway
{
    /// <summary>Publishes everything that happens in a scenario (<see cref="TelegramScenario.Names"/>), in order.</summary>
    public async Task PlayAsync(string scenario, CancellationToken ct = default)
    {
        foreach (var recorded in TelegramScenario.Load(scenario).Events(time.GetUtcNow()))
        {
            await publish.Publish(
                recorded.Message,
                recorded.Message.GetType(),
                Pipe.Execute<PublishContext>(context => context.MessageId = recorded.Id),
                ct);
        }
    }

    public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        return publish.Publish(
            new TelegramGatewayStatusReported(
                requestId, now, nameof(GatewayProvider.Fake), Connected: true, now, null, null, null),
            ct);
    }
}
