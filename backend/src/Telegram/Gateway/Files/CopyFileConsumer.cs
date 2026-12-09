using MassTransit;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Files;

/// <summary>Does <see cref="ITelegramGateway.CopyFileAsync"/> and answers through the events' queue.</summary>
internal sealed class CopyFileConsumer(FileCopier copier, IEventSink sink, TimeProvider time) : IConsumer<CopyTelegramFile>
{
    public async Task Consume(ConsumeContext<CopyTelegramFile> context)
    {
        var answer = await copier.CopyAsync(context.Message, context.CancellationToken);
        await sink.DeliverAsync(new GatewayEvent(Guid.NewGuid(), answer, time.GetUtcNow()), context.CancellationToken);
    }
}
