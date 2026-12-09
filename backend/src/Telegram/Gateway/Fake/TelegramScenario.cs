using System.Text.Json;
using Platform.Telegram.Gateway.BotApi;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// A recorded piece of a channel's life: the updates as the Bot API gives them, in <c>Fake/Scenarios/*.json</c>. The content
/// is invented. Every scenario is about the same channel and its discussion group, and the updates go through the same
/// reader as Telegram's own.
/// </summary>
public sealed class TelegramScenario
{
    /// <summary>The channel of the scenarios.</summary>
    public const long ChannelId = -1001000000001;

    /// <summary>The discussion group of the channel.</summary>
    public const long GroupId = -1001000000002;

    private const string _prefix = "scenarios/";

    private TelegramScenario(string name, IReadOnlyList<RecordedBatch> batches)
    {
        Name = name;
        Batches = batches;
    }

    /// <summary>The names of all scenarios, in the order they are played: from the bot's coming to its removal.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "access-granted", "new-post", "edit", "album", "media", "comments", "channel-comment", "disorder", "access-lost",
    ];

    public string Name { get; }

    internal IReadOnlyList<RecordedBatch> Batches { get; }

    /// <summary>Reads a scenario by its name, the file name without <c>.json</c>.</summary>
    public static TelegramScenario Load(string name) =>
        Read(name, _prefix + name, $"No scenario '{name}'; there are: {string.Join(", ", Names)}.");

    /// <summary>
    /// The recorded past posts of the fake channel (<c>Fake/History</c>): the same format as a scenario, but never played
    /// as updates; <see cref="FakeHistorySource"/> answers history requests with them (ADR-0241).
    /// </summary>
    public static TelegramScenario LoadHistory(string name) =>
        Read(name, "history/" + name, $"No recorded history '{name}'.");

    private static TelegramScenario Read(string name, string resource, string missing)
    {
        using var file = typeof(TelegramScenario).Assembly.GetManifestResourceStream(resource)
            ?? throw new ArgumentException(missing, nameof(name));
        var recorded = JsonSerializer.Deserialize<Recording>(file, BotApiJson.Options)!;
        return new TelegramScenario(name, [.. recorded.Batches.Select(updates => new RecordedBatch(updates))]);
    }

    /// <summary>The events the scenario gives the core, in the order of the recording, repeated ones included.</summary>
    public IReadOnlyList<GatewayEvent> Events(DateTimeOffset receivedAt) =>
        [.. Batches.SelectMany(batch => batch.Read(receivedAt)).Select(u => u.Event).OfType<GatewayEvent>()];

    private sealed record Recording(string About, IReadOnlyList<IReadOnlyList<JsonElement>> Batches);
}

/// <summary>The updates of one answer of <c>getUpdates</c>.</summary>
internal sealed class RecordedBatch(IReadOnlyList<JsonElement> updates)
{
    public IReadOnlyList<JsonElement> Updates { get; } = updates;

    public long LastId { get; } = updates.Max(update => update.GetProperty("update_id").GetInt64());

    public IReadOnlyList<TelegramUpdate> Read(DateTimeOffset now) =>
        [.. Updates.Select(update => BotApiUpdateReader.Read(update, now))];
}
