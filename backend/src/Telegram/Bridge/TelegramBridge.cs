using System.Runtime.ExceptionServices;
using MassTransit;
using MassTransit.Middleware;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Bridge;

internal sealed class QueuedTelegramGateway(IPublishEndpoint publish) : ITelegramGateway
{
    public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default) =>
        publish.Publish(new ReportTelegramGatewayStatus(requestId), ct);

    public Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default) => publish.Publish(command, ct);

    public Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default) => publish.Publish(command, ct);

    public Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default) => publish.Publish(command, ct);

    public Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default) => publish.Publish(command, ct);
}

/// <summary>Every command of <see cref="ITelegramGateway"/> is consumed here and goes to the gateway's queue.</summary>
internal sealed class TelegramCommandRelayConsumer(TelegramBridge bridge)
    : IConsumer<ReportTelegramGatewayStatus>, IConsumer<CopyTelegramFile>, IConsumer<ReadTelegramHistory>,
        IConsumer<ReadTelegramComments>, IConsumer<SendTelegramAnnouncement>
{
    public Task Consume(ConsumeContext<ReportTelegramGatewayStatus> context) => bridge.SendCommandAsync(context);

    public Task Consume(ConsumeContext<CopyTelegramFile> context) => bridge.SendCommandAsync(context);

    public Task Consume(ConsumeContext<ReadTelegramHistory> context) => bridge.SendCommandAsync(context);

    public Task Consume(ConsumeContext<ReadTelegramComments> context) => bridge.SendCommandAsync(context);

    public Task Consume(ConsumeContext<SendTelegramAnnouncement> context) => bridge.SendCommandAsync(context);
}

/// <summary>
/// The core's connection to the gateway's queues. The gateway may stand on another server and is trusted with these
/// queues only, so its messages do not reach the consumers of the core as they are: the bridge takes the known events one
/// by one, in order, and publishes their content on the core's bus under the same message id; headers and addresses the
/// gateway gave are dropped. An event leaves the queue after the core's broker took it.
/// The bridge's bus starts in the background: the workers do not wait for it and run while it has no connection.
/// </summary>
internal sealed partial class TelegramBridge : IHostedService, IDisposable
{
    private static readonly TimeSpan _retryPause = TimeSpan.FromSeconds(1);

    private readonly IBus _core;
    private readonly TelegramGatewayWatch _watch;
    private readonly IBusControl _bus;
    private readonly ILogger<TelegramBridge> _log;
    private readonly CancellationTokenSource _stopping = new();
    private Task _started = Task.CompletedTask;

    public TelegramBridge(
        IBus core, RabbitMqEndpoint broker, RabbitMqTls tls, TelegramGatewayWatch watch, ILogger<TelegramBridge> log)
    {
        _core = core;
        _watch = watch;
        _log = log;
        _bus = Bus.Factory.CreateUsingRabbitMq(bus =>
        {
            bus.Host(broker, tls);
            bus.ReceiveEndpoint(TelegramQueues.Events, endpoint =>
            {
                // Only what is sent to the queue by name: on a shared broker the events published below do not return.
                endpoint.ConfigureConsumeTopology = false;
                endpoint.PublishFaults = false;
                endpoint.SingleActiveConsumer = true;
                endpoint.PrefetchCount = 1;
                endpoint.ConfigureError(error =>
                {
                    // An event cut short by the stop goes back to the head of the queue; only one that cannot be read
                    // goes to the _error queue.
                    error.UseExecute(context =>
                    {
                        if (_stopping.IsCancellationRequested)
                        {
                            ExceptionDispatchInfo.Throw(context.Exception);
                        }
                    });
                    error.UseFilter(new ErrorTransportFilter());
                });
                endpoint.Handler<TelegramMessageReceived>(PublishAsync);
                endpoint.Handler<TelegramAccessChanged>(PublishAsync);
                endpoint.Handler<TelegramGatewayStatusReported>(PublishAsync);
                endpoint.Handler<TelegramFileCopied>(PublishAsync);
                endpoint.Handler<TelegramFileNotCopied>(PublishAsync);
                endpoint.Handler<TelegramHistoryRead>(PublishAsync);
                endpoint.Handler<TelegramHistoryNotRead>(PublishAsync);
                endpoint.Handler<TelegramCommentsRead>(PublishAsync);
                endpoint.Handler<TelegramCommentsNotRead>(PublishAsync);
                endpoint.Handler<TelegramAnnouncementSent>(PublishAsync);
                endpoint.Handler<TelegramAnnouncementNotSent>(PublishAsync);
            });
        });
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _started = Task.Run(StartBusAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await _started;
        await _bus.StopAsync(cancellationToken);
    }

    public void Dispose() => _stopping.Dispose();

    public async Task SendCommandAsync<T>(ConsumeContext<T> command)
        where T : class
    {
        var endpoint = await _bus.GetSendEndpoint(TelegramQueues.CommandsAddress);
        await endpoint.Send(command.Message, context => context.MessageId = command.MessageId, command.CancellationToken);
        _watch.CommandSent(typeof(T).Name);
    }

    /// <summary>Asks the gateway how it is, for <see cref="TelegramGatewayWatch"/>: straight to its queue.</summary>
    public async Task RequestStatusAsync(CancellationToken ct)
    {
        var endpoint = await _bus.GetSendEndpoint(TelegramQueues.CommandsAddress);
        await endpoint.Send(new ReportTelegramGatewayStatus(Guid.NewGuid()), ct);
        _watch.CommandSent(nameof(ReportTelegramGatewayStatus));
    }

    private async Task StartBusAsync()
    {
        try
        {
            await _bus.StartAsync(_stopping.Token);
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            // Stopping before the first connection.
        }
        catch (Exception error)
        {
            LogNotStarted(_log, error);
        }
    }

    // Tried until the core's broker takes it or the host stops: the next events wait, so their order holds.
    private async Task PublishAsync<T>(ConsumeContext<T> received)
        where T : class
    {
        if (received.Message is TelegramGatewayStatusReported status)
        {
            _watch.Reported(status);
        }

        while (true)
        {
            try
            {
                await _core.Publish(received.Message, context => context.MessageId = received.MessageId, _stopping.Token);
                _watch.EventRelayed(
                    typeof(T).Name,
                    received.SentTime is { } sent ? new DateTimeOffset(DateTime.SpecifyKind(sent, DateTimeKind.Utc)) : null);
                return;
            }
            catch (Exception error) when (!_stopping.IsCancellationRequested)
            {
                LogNotPublished(_log, error, typeof(T).Name);
                await Task.Delay(_retryPause, _stopping.Token);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The Telegram bridge did not start; the rest of the host works without it")]
    private static partial void LogNotStarted(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Telegram event {Event} was not published; it will be tried again")]
    private static partial void LogNotPublished(ILogger logger, Exception error, string @event);
}
