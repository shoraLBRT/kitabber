using MassTransit;

namespace Platform.Telegram.Gateway.Limits;

/// <summary>
/// Every command of the core taken from the gateway's queue (ADR-0258): its time in the queue, the commands being answered
/// and the outcome of each attempt, on the meter of <see cref="GatewayState"/>.
/// </summary>
internal sealed class CommandMetricsFilter<T>(GatewayState state) : IFilter<ConsumeContext<T>>
    where T : class
{
    public async Task Send(ConsumeContext<T> context, IPipe<ConsumeContext<T>> next)
    {
        DateTimeOffset? sentAt = context.SentTime is { } sent ? new DateTimeOffset(DateTime.SpecifyKind(sent, DateTimeKind.Utc)) : null;
        using var run = state.CommandTaken(typeof(T).Name, sentAt);
        await next.Send(context);
        run.Done();
    }

    public void Probe(ProbeContext context) => context.CreateFilterScope("telegramCommandMetrics");
}
