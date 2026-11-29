using MassTransit;

// Consumers that ConsumerQueueTests feeds to the queue check; no bus registers them.
namespace Platform.Architecture.Tests.Fakes
{
    public sealed record FakeAccountDeleted(Guid AccountId);
}

namespace Platform.Architecture.Tests.Fakes.Polls
{
    /// <summary>Has the class name of the Preferences fake: both get the queue <c>account-deleted</c>.</summary>
    public sealed class AccountDeletedConsumer : IConsumer<FakeAccountDeleted>
    {
        public Task Consume(ConsumeContext<FakeAccountDeleted> context) => Task.CompletedTask;
    }

    public sealed class PollsAccountDeletedConsumer : IConsumer<FakeAccountDeleted>
    {
        public Task Consume(ConsumeContext<FakeAccountDeleted> context) => Task.CompletedTask;
    }

    /// <summary>A distinct class name whose definition names the queue of <see cref="PollsAccountDeletedConsumer"/>.</summary>
    public sealed class RenamedConsumer : IConsumer<FakeAccountDeleted>
    {
        public Task Consume(ConsumeContext<FakeAccountDeleted> context) => Task.CompletedTask;
    }

    public sealed class RenamedConsumerDefinition : ConsumerDefinition<RenamedConsumer>
    {
        public RenamedConsumerDefinition() => EndpointName = "polls-account-deleted";
    }
}

namespace Platform.Architecture.Tests.Fakes.Preferences
{
    public sealed class AccountDeletedConsumer : IConsumer<FakeAccountDeleted>
    {
        public Task Consume(ConsumeContext<FakeAccountDeleted> context) => Task.CompletedTask;
    }
}
