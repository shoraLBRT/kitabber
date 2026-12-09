using MassTransit;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.History;

/// <summary>Answers <see cref="ReadTelegramHistory"/> with a page or with the reason there is none (ADR-0241).</summary>
internal sealed class ReadHistoryConsumer(IHistorySource history, IEventSink sink, TimeProvider time)
    : IConsumer<ReadTelegramHistory>
{
    /// <summary>The most messages of one page, whatever the command asks: an event must stay small.</summary>
    public const int MaxLimit = 100;

    public async Task Consume(ConsumeContext<ReadTelegramHistory> context)
    {
        var command = context.Message;
        object answer;
        try
        {
            var page = await history.ReadAsync(
                command.ChannelId, command.BeforeMessageId, Math.Clamp(command.Limit, 1, MaxLimit), context.CancellationToken);
            answer = new TelegramHistoryRead(command.RequestId, command.ChannelId, page.Messages, page.NextBeforeMessageId);
        }
        catch (TelegramHistoryRefusedException refused)
        {
            answer = new TelegramHistoryNotRead(command.RequestId, command.ChannelId, refused.Failure);
        }

        await sink.DeliverAsync(new GatewayEvent(Guid.NewGuid(), answer, time.GetUtcNow()), context.CancellationToken);
    }
}
