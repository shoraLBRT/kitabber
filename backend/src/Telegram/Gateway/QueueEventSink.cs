using MassTransit;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway;

/// <summary>
/// Sends the events to the queue <see cref="TelegramQueues.Events"/>. The broker confirms each one when it is in the
/// queue (publisher confirms, <c>mandatory</c>); without an answer in <see cref="Timeout"/> the event counts as not taken.
/// </summary>
internal sealed class QueueEventSink(IBus bus, TimeProvider time) : IEventSink
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task DeliverAsync(GatewayEvent gatewayEvent, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(Timeout, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            // Without a connection MassTransit waits for one and does not always look at the token.
            await SendAsync(gatewayEvent, both.Token).WaitAsync(both.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The broker did not confirm the event in time");
        }
    }

    private async Task SendAsync(GatewayEvent gatewayEvent, CancellationToken ct)
    {
        var endpoint = await bus.GetSendEndpoint(TelegramQueues.EventsAddress);
        await endpoint.Send(
            gatewayEvent.Message,
            gatewayEvent.Message.GetType(),
            Pipe.Execute<SendContext>(context =>
            {
                context.MessageId = gatewayEvent.Id;
                if (context.TryGetPayload<RabbitMqSendContext>(out var rabbit))
                {
                    rabbit.Mandatory = true;
                }
            }),
            ct);
    }
}

/// <summary>Answers <see cref="ITelegramGateway.RequestStatusAsync"/>, also while Telegram is away.</summary>
internal sealed class StatusCommandConsumer(GatewayState state, IEventSink sink) : IConsumer<ReportTelegramGatewayStatus>
{
    public Task Consume(ConsumeContext<ReportTelegramGatewayStatus> context)
    {
        var status = state.Report(context.Message.RequestId);
        return sink.DeliverAsync(new GatewayEvent(Guid.NewGuid(), status, status.At), context.CancellationToken);
    }
}
