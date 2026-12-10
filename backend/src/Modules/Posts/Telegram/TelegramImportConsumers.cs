using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Media.Contracts;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>
/// The next page of an uploaded Telegram Desktop export is due (E19-08, ADR-0253): the module reads it from the kept
/// messages, as the gateway reads a page of the history (<see cref="ReadTelegramHistory"/>).
/// </summary>
[MessageUrn(ReadTelegramArchivePage.Name)]
[EntityName(ReadTelegramArchivePage.Name)]
public sealed record ReadTelegramArchivePage(Guid RequestId)
{
    public const string Name = "posts.telegram.archive-page.v1";
}

/// <summary>The gateway's answers to the page requests of an import (ADR-0241).</summary>
public sealed class TelegramHistoryConsumer(TelegramImports imports)
    : IConsumer<TelegramHistoryRead>, IConsumer<TelegramHistoryNotRead>, IConsumer<ReadTelegramArchivePage>,
        IConsumer<TelegramCommentsNotRead>
{
    public Task Consume(ConsumeContext<TelegramCommentsNotRead> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return imports.CommentsNotReadAsync(context.Message, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<ReadTelegramArchivePage> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return imports.ReadArchiveAsync(context.Message, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<TelegramHistoryRead> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return imports.ReadAsync(context.Message, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<TelegramHistoryNotRead> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return imports.NotReadAsync(context.Message, context.CancellationToken);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="TelegramHistoryConsumer"/> (ADR-0005).</summary>
public sealed class TelegramHistoryConsumerDefinition : ModuleConsumerDefinition<TelegramHistoryConsumer, PostsDbContext>;

/// <summary>A copied file lets the page of an import that waited for it go on (ADR-0240, ADR-0241).</summary>
public sealed class TelegramImportCopyConsumer(TelegramImports imports, TelegramRelays relays) : IConsumer<TelegramMediaCopyFinished>
{
    public async Task Consume(ConsumeContext<TelegramMediaCopyFinished> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await imports.CopiedAsync(context.Message.OwnerAccountId, context.CancellationToken);
        // The new posts of the owner's channels wait for files the same way (ADR-0242).
        await relays.CopiedAsync(context.Message.OwnerAccountId, context.CancellationToken);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="TelegramImportCopyConsumer"/> (ADR-0005).</summary>
public sealed class TelegramImportCopyConsumerDefinition : ModuleConsumerDefinition<TelegramImportCopyConsumer, PostsDbContext>;

/// <summary>The new posts of linked channels and the nudges of the pass (E19-09, ADR-0242).</summary>
public sealed class TelegramRelayConsumer(TelegramRelays relays) : IConsumer<TelegramMessageReceived>, IConsumer<TelegramRelayDue>
{
    public Task Consume(ConsumeContext<TelegramMessageReceived> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return relays.ReceiveAsync(context.Message, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<TelegramRelayDue> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return relays.DueAsync(context.Message.RelayId, context.CancellationToken);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="TelegramRelayConsumer"/> (ADR-0005).</summary>
public sealed class TelegramRelayConsumerDefinition : ModuleConsumerDefinition<TelegramRelayConsumer, PostsDbContext>;

/// <summary>
/// Passes over the running imports in the workers every <c>Posts:TelegramImport:SweepSeconds</c>
/// (<see cref="TelegramImports.SweepAsync"/>): a started import gets its first page here, and an import that lost a
/// message or a worker goes on. The same pass nudges the relays of new posts whose time has come (ADR-0242).
/// </summary>
internal sealed partial class TelegramImportService(
    IServiceScopeFactory scopes, TimeProvider time, IConfiguration configuration, ILogger<TelegramImportService> log)
    : BackgroundService
{
    private readonly TimeSpan _interval = PostsSettings.ReadTelegramImportSweep(configuration);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(_interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the next instance goes on.
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TelegramImports>().SweepAsync(ct);
            var bus = scope.ServiceProvider.GetRequiredService<IBus>();
            foreach (var relay in await scope.ServiceProvider.GetRequiredService<TelegramRelays>().DueRelaysAsync(ct))
            {
                await bus.Publish(new TelegramRelayDue(relay), ct);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogPassFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The pass over the imports of channels failed; the next one tries again")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
