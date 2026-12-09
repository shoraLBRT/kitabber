using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Platform.Messaging;

/// <summary>
/// <see cref="IModuleOutbox{TContext}"/> for code of a module that runs only inside the module's own consumers, in a
/// host without the module's bus outbox — the workers (ADR-0005, ADR-0240). It publishes through the consume context,
/// whose outbox (<see cref="ModuleConsumerDefinition{TConsumer, TContext}"/>) is in <typeparamref name="TContext"/>, so
/// the messages leave with the consumer's changes. Outside a consumer it has nothing to write to: do not use it there.
/// </summary>
public static class ConsumerModuleOutboxExtensions
{
    /// <summary>Registers it unless the host already has the module's outbox.</summary>
    public static IServiceCollection AddModuleConsumerOutbox<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IModuleOutbox<TContext>, ConsumerModuleOutbox<TContext>>();
        return services;
    }
}

internal sealed class ConsumerModuleOutbox<TContext>(IPublishEndpoint publisher, ISendEndpointProvider sender)
    : IModuleOutbox<TContext>
    where TContext : DbContext
{
    public Task Publish<T>(T message, CancellationToken cancellationToken = default)
        where T : class => publisher.Publish(message, cancellationToken);

    public Task Publish<T>(T message, IPipe<PublishContext<T>> publishPipe, CancellationToken cancellationToken = default)
        where T : class => publisher.Publish(message, publishPipe, cancellationToken);

    public Task Publish<T>(T message, IPipe<PublishContext> publishPipe, CancellationToken cancellationToken = default)
        where T : class => publisher.Publish(message, publishPipe, cancellationToken);

    public Task Publish(object message, CancellationToken cancellationToken = default) =>
        publisher.Publish(message, cancellationToken);

    public Task Publish(object message, IPipe<PublishContext> publishPipe, CancellationToken cancellationToken = default) =>
        publisher.Publish(message, publishPipe, cancellationToken);

    public Task Publish(object message, Type messageType, CancellationToken cancellationToken = default) =>
        publisher.Publish(message, messageType, cancellationToken);

    public Task Publish(
        object message,
        Type messageType,
        IPipe<PublishContext> publishPipe,
        CancellationToken cancellationToken = default) =>
        publisher.Publish(message, messageType, publishPipe, cancellationToken);

    public Task Publish<T>(object values, CancellationToken cancellationToken = default)
        where T : class => publisher.Publish<T>(values, cancellationToken);

    public Task Publish<T>(object values, IPipe<PublishContext<T>> publishPipe, CancellationToken cancellationToken = default)
        where T : class => publisher.Publish(values, publishPipe, cancellationToken);

    public Task Publish<T>(object values, IPipe<PublishContext> publishPipe, CancellationToken cancellationToken = default)
        where T : class => publisher.Publish<T>(values, publishPipe, cancellationToken);

    public ConnectHandle ConnectPublishObserver(IPublishObserver observer) => publisher.ConnectPublishObserver(observer);

    public Task<ISendEndpoint> GetSendEndpoint(Uri address) => sender.GetSendEndpoint(address);

    public ConnectHandle ConnectSendObserver(ISendObserver observer) => sender.ConnectSendObserver(observer);
}
