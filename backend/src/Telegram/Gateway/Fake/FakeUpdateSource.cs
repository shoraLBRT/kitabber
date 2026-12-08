using Platform.Telegram.Gateway.BotApi;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// The fake of Telegram: plays the recorded scenarios batch by batch and then stays quiet. Like Telegram, it gives a batch
/// again until the offset has passed it.
/// </summary>
internal sealed class FakeUpdateSource(IReadOnlyList<TelegramScenario> scenarios, TimeProvider time) : IUpdateSource
{
    private readonly IReadOnlyList<RecordedBatch> _batches = [.. scenarios.SelectMany(s => s.Batches)];
    private int _next;
    private bool _given;

    public string Name => nameof(GatewayProvider.Fake);

    public async Task<IReadOnlyList<TelegramUpdate>> ReceiveAsync(long? offset, CancellationToken ct)
    {
        if (_given && offset > _batches[_next].LastId)
        {
            _next++;
            _given = false;
        }

        if (_next == _batches.Count)
        {
            await Task.Delay(BotApiUpdateSource.LongPoll, time, ct);
            return [];
        }

        _given = true;
        return _batches[_next].Read(time.GetUtcNow());
    }
}
