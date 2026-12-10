using MassTransit;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.History;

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

    /// <summary>The past posts of each channel the bot sees; a channel not here answers <see cref="TelegramHistoryFailure.NoAccess"/>.</summary>
    public Dictionary<long, List<TelegramMessageReceived>> ChannelHistory { get; } = [];

    /// <summary>When set, every history request is answered with this failure.</summary>
    public TelegramHistoryFailure? HistoryFailure { get; set; }

    /// <summary>The history requests in the order they came.</summary>
    public List<ReadTelegramHistory> HistoryRequests { get; } = [];

    /// <summary>When <c>false</c>, history requests are only noted in <see cref="HistoryRequests"/>, not answered.</summary>
    public bool AnswerHistory { get; set; } = true;

    /// <summary>
    /// The past messages of each channel's discussion group: the copies of its posts and the comments in their threads
    /// (E19-15); a channel not here answers comment requests with <see cref="TelegramHistoryFailure.NoAccess"/>.
    /// </summary>
    public Dictionary<long, List<TelegramMessageReceived>> GroupHistory { get; } = [];

    /// <summary>The comment requests in the order they came.</summary>
    public List<ReadTelegramComments> CommentRequests { get; } = [];

    /// <summary>The announcements in the order they came (FR-TG-8, ADR-0257).</summary>
    public List<SendTelegramAnnouncement> Announcements { get; } = [];

    /// <summary>When set, every announcement is answered with this failure.</summary>
    public TelegramAnnouncementFailure? AnnouncementFailure { get; set; }

    /// <summary>
    /// Whether the channel tells the bot of its own announcement, as a new post of the same number (ADR-0003, В12): the
    /// core must not carry it back.
    /// </summary>
    public bool EchoAnnouncements { get; set; } = true;

    private int _nextAnnouncement = 100_000;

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

    public async Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (HistoryRequests)
        {
            HistoryRequests.Add(command);
        }

        if (!AnswerHistory)
        {
            return;
        }

        if (HistoryFailure is { } failure || !ChannelHistory.TryGetValue(command.ChannelId, out var known))
        {
            await publish.Publish(
                new TelegramHistoryNotRead(command.RequestId, command.ChannelId, HistoryFailure ?? TelegramHistoryFailure.NoAccess), ct);
            return;
        }

        var (messages, next) = HistoryPages.Cut(known, command.BeforeMessageId, command.Limit);
        await publish.Publish(new TelegramHistoryRead(command.RequestId, command.ChannelId, messages, next), ct);
    }

    public async Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (CommentRequests)
        {
            CommentRequests.Add(command);
        }

        if (HistoryFailure is { } failure || !GroupHistory.TryGetValue(command.ChannelId, out var known))
        {
            await publish.Publish(
                new TelegramCommentsNotRead(
                    command.RequestId, command.ChannelId, command.MessageId, HistoryFailure ?? TelegramHistoryFailure.NoAccess),
                ct);
            return;
        }

        var (copy, messages, next) = HistoryPages.CutComments(
            known, command.ChannelId, command.MessageId, command.AfterMessageId, command.Limit);
        await publish.Publish(
            new TelegramCommentsRead(command.RequestId, command.ChannelId, command.MessageId, copy, messages, next), ct);
    }

    public async Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (Announcements)
        {
            Announcements.Add(command);
        }

        if (AnnouncementFailure is { } failure)
        {
            await publish.Publish(new TelegramAnnouncementNotSent(command.RequestId, command.ChannelId, failure), ct);
            return;
        }

        var message = Interlocked.Increment(ref _nextAnnouncement);
        await publish.Publish(new TelegramAnnouncementSent(command.RequestId, command.ChannelId, message), ct);
        if (EchoAnnouncements)
        {
            await publish.Publish(
                new TelegramMessageReceived
                {
                    UpdateId = message,
                    ReceivedAt = time.GetUtcNow(),
                    Chat = new TelegramChat(command.ChannelId, TelegramChatKind.Channel, "Канал", null),
                    MessageId = message,
                    SentAt = time.GetUtcNow(),
                    Text = $"{command.Title}\n\n{command.Excerpt}\n\n{command.LinkText}",
                },
                ct);
        }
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
