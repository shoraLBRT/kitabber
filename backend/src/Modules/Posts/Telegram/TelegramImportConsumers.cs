using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Media.Contracts;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>The gateway's answers to the page requests of an import (ADR-0241).</summary>
public sealed class TelegramHistoryConsumer(TelegramImports imports)
    : IConsumer<TelegramHistoryRead>, IConsumer<TelegramHistoryNotRead>
{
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
public sealed class TelegramImportCopyConsumer(TelegramImports imports) : IConsumer<TelegramMediaCopyFinished>
{
    public Task Consume(ConsumeContext<TelegramMediaCopyFinished> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return imports.CopiedAsync(context.Message.OwnerAccountId, context.CancellationToken);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="TelegramImportCopyConsumer"/> (ADR-0005).</summary>
public sealed class TelegramImportCopyConsumerDefinition : ModuleConsumerDefinition<TelegramImportCopyConsumer, PostsDbContext>;

/// <summary>
/// Passes over the running imports in the workers every <c>Posts:TelegramImport:SweepSeconds</c>
/// (<see cref="TelegramImports.SweepAsync"/>): a started import gets its first page here, and an import that lost a
/// message or a worker goes on.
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
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogPassFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The pass over the imports of channels failed; the next one tries again")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
