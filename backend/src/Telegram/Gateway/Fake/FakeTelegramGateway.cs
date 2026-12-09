using MassTransit;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// The whole gateway for the tests of the core's modules: no queue and no second host. It publishes the events of the
/// recorded scenarios on the core's bus, as the bridge does, and answers the commands at once. A file is copied by
/// <see cref="Upload"/>, which puts the bytes of <see cref="Files"/> where the address names; without it nothing is copied.
/// </summary>
public sealed class FakeTelegramGateway(IPublishEndpoint publish, TimeProvider time) : ITelegramGateway
{
    /// <summary>What the files are.</summary>
    public FakeTelegramFiles Files { get; } = new();

    /// <summary>Puts the bytes to the upload address of a command: the test's way into its storage.</summary>
    public Func<Uri, byte[], CancellationToken, Task>? Upload { get; set; }

    /// <summary>Publishes everything that happens in a scenario (<see cref="TelegramScenario.Names"/>), in order.</summary>
    public async Task PlayAsync(string scenario, CancellationToken ct = default)
    {
        foreach (var recorded in TelegramScenario.Load(scenario).Events(time.GetUtcNow()))
        {
            await publish.Publish(
                recorded.Message,
                recorded.Message.GetType(),
                Pipe.Execute<PublishContext>(context => context.MessageId = recorded.Id),
                ct);
        }
    }

    public Task RequestStatusAsync(Guid requestId, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        return publish.Publish(
            new TelegramGatewayStatusReported(
                requestId, now, nameof(GatewayProvider.Fake), Connected: true, now, null, null, null),
            ct);
    }

    public async Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var content = Files.Content(command.FileId);
        if (content is null || Upload is null)
        {
            await publish.Publish(new TelegramFileNotCopied(command.CopyId, TelegramFileFailure.Unavailable), ct);
        }
        else if (content.LongLength > command.Limit)
        {
            await publish.Publish(new TelegramFileNotCopied(command.CopyId, TelegramFileFailure.TooLarge), ct);
        }
        else
        {
            await Upload(command.UploadUrl, content, ct);
            await publish.Publish(new TelegramFileCopied(command.CopyId, content.LongLength), ct);
        }
    }
}
