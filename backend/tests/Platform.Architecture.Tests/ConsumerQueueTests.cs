using System.Reflection;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Messaging;

namespace Platform.Architecture.Tests;

/// <summary>A message consumer and the queue MassTransit gives it.</summary>
public sealed record ConsumerEndpoint(string Queue, Type Consumer);

/// <summary>
/// Every message consumer of the platform has a queue of its own (ADR-0005, item 8; #506). MassTransit names a
/// consumer's queue after its class, without the module, and two consumers with one queue name share the queue: each
/// message reaches only one of them.
/// </summary>
public sealed class ConsumerQueueTests
{
    [Fact]
    public void EveryConsumerHasItsOwnQueue()
    {
        var platform = ModuleBoundaries.ReadClosure(AppContext.BaseDirectory, ModuleBoundaries.Hosts)
            .Select(a => a.Name)
            .Where(name => name.StartsWith("Platform.", StringComparison.Ordinal))
            .Select(name => Assembly.Load(new AssemblyName(name)))
            .ToList();
        var queues = ConsumerQueues.Read(platform.SelectMany(a => a.GetTypes()), ConsumerQueues.PlatformFormatter());

        // Not vacuous: the two account.deleted consumers that once shared a queue (#505) are scanned.
        Assert.Contains(queues, q => q.Consumer.Name == "AccountDeletedConsumer" && q.Queue == "account-deleted");
        Assert.Contains(queues, q => q.Consumer.Name == "PollsAccountDeletedConsumer");
        Assert.Empty(ConsumerQueues.CheckUnique(queues));
    }

    [Fact]
    public void PlatformNamesQueuesInKebabCase() =>
        Assert.Equal("polls-account-deleted", ConsumerQueues.PlatformFormatter().Consumer<Fakes.Polls.PollsAccountDeletedConsumer>());

    [Fact]
    public void ConsumersWithOneClassNameAreReported()
    {
        var queues = ConsumerQueues.Read(
            [typeof(Fakes.Polls.AccountDeletedConsumer), typeof(Fakes.Preferences.AccountDeletedConsumer)],
            ConsumerQueues.PlatformFormatter());

        var violation = Assert.Single(ConsumerQueues.CheckUnique(queues));
        Assert.Contains("account-deleted", violation, StringComparison.Ordinal);
        Assert.Contains(typeof(Fakes.Polls.AccountDeletedConsumer).FullName!, violation, StringComparison.Ordinal);
        Assert.Contains(typeof(Fakes.Preferences.AccountDeletedConsumer).FullName!, violation, StringComparison.Ordinal);
    }

    [Fact]
    public void ConsumerDefinitionEndpointNameIsTheQueue()
    {
        var queues = ConsumerQueues.Read(
            [
                typeof(Fakes.Polls.PollsAccountDeletedConsumer),
                typeof(Fakes.Polls.RenamedConsumer),
                typeof(Fakes.Polls.RenamedConsumerDefinition),
            ],
            ConsumerQueues.PlatformFormatter());

        Assert.Contains(queues, q => q.Consumer == typeof(Fakes.Polls.RenamedConsumer) && q.Queue == "polls-account-deleted");
        var violation = Assert.Single(ConsumerQueues.CheckUnique(queues));
        Assert.Contains(nameof(Fakes.Polls.RenamedConsumer), violation, StringComparison.Ordinal);
    }

    [Fact]
    public void DistinctQueuesPass() => Assert.Empty(ConsumerQueues.CheckUnique(ConsumerQueues.Read(
        [typeof(Fakes.Polls.PollsAccountDeletedConsumer), typeof(Fakes.Preferences.AccountDeletedConsumer)],
        ConsumerQueues.PlatformFormatter())));
}

/// <summary>Reads the queue names of message consumers the way the platform's bus names them.</summary>
public static class ConsumerQueues
{
    /// <summary>The endpoint name formatter the platform's bus is configured with (<c>AddPlatformMessaging</c>).</summary>
    public static IEndpointNameFormatter PlatformFormatter()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [MessagingServiceCollectionExtensions.TransportKey] = nameof(MessagingTransport.InMemory),
            })
            .Build();
        using var services = new ServiceCollection().AddPlatformMessaging(configuration).BuildServiceProvider();
        return services.GetRequiredService<IEndpointNameFormatter>();
    }

    /// <summary>
    /// The queue of each consumer among <paramref name="types"/>: the <c>EndpointName</c> of its consumer definition
    /// (also looked for among <paramref name="types"/>) when it sets one, otherwise what the formatter makes of it.
    /// </summary>
    public static IReadOnlyList<ConsumerEndpoint> Read(IEnumerable<Type> types, IEndpointNameFormatter formatter)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(formatter);
        var concrete = types.Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }).ToList();
        var definitions = concrete
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IConsumerDefinition<>))
                .Select(i => (Consumer: i.GetGenericArguments()[0], Definition: t)))
            .ToDictionary(d => d.Consumer, d => d.Definition);
        var consumerName = typeof(IEndpointNameFormatter).GetMethod(nameof(IEndpointNameFormatter.Consumer))!;

        return concrete.Where(t => typeof(IConsumer).IsAssignableFrom(t))
            .Select(consumer => new ConsumerEndpoint(
                definitions.TryGetValue(consumer, out var definition)
                    ? ((IConsumerDefinition)Activator.CreateInstance(definition)!).GetEndpointName(formatter)
                    : (string)consumerName.MakeGenericMethod(consumer).Invoke(formatter, null)!,
                consumer))
            .ToList();
    }

    /// <summary>A line for each queue that more than one consumer type reads, naming the clashing types.</summary>
    public static IReadOnlyList<string> CheckUnique(IEnumerable<ConsumerEndpoint> queues) =>
        [
            .. queues.DistinctBy(q => q.Consumer)
                .GroupBy(q => q.Queue, StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => $"queue '{g.Key}' is shared by {string.Join(", ", g.Select(q => q.Consumer.FullName).Order(StringComparer.Ordinal))}"),
        ];
}
