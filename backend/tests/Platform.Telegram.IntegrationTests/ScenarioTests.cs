using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway;
using Platform.Telegram.Gateway.Fake;
using Platform.Testing.Time;

namespace Platform.Telegram.IntegrationTests;

/// <summary>E19-02 (#219): what the recorded scenarios of a channel become in the core's contract.</summary>
public sealed class ScenarioTests
{
    [Fact]
    public void EveryRecordedFileIsListedAndReadable()
    {
        var files = typeof(TelegramScenario).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("scenarios/", StringComparison.Ordinal))
            .Select(n => n["scenarios/".Length..]);

        Assert.Equal(files.Order(StringComparer.Ordinal), TelegramScenario.Names.Order(StringComparer.Ordinal));
        Assert.All(TelegramScenario.Names, name => Assert.NotEmpty(Events(name)));
        Assert.Throws<ArgumentException>(() => TelegramScenario.Load("no-such"));
    }

    [Fact]
    public void ANewPostKeepsItsMarkup()
    {
        var posts = Messages("new-post");

        Assert.Equal([101, 102], posts.Select(p => p.MessageId)); // The pinning of the post is a service message.
        var post = posts[0];
        Assert.Equal(
            new TelegramChat(TelegramScenario.ChannelId, TelegramChatKind.Channel, "Записки садовника", "sadovnik_fixture"), post.Chat);
        Assert.Null(post.Sender);
        Assert.Null(post.EditedAt);
        Assert.Null(post.Forward);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 9, 1, 40, TimeSpan.Zero), post.SentAt);
        Assert.Equal(TestClock.Start, post.ReceivedAt);
        Assert.Equal(["bold", "text_link", "pre"], post.Entities.Select(e => e.Type));
        Assert.Equal(
            ["Когда сажать чеснок 🧄", "в таблице", "glubina = 2 * vysota"],
            post.Entities.Select(e => post.Text.Substring(e.Offset, e.Length)));
        Assert.Equal("https://example.org/garlic", post.Entities[1].Url);
        Assert.Equal("python", post.Entities[2].Language);
    }

    [Fact]
    public void AnEditIsTheSameMessageWithItsTime()
    {
        var versions = Messages("edit");

        Assert.Equal(4, versions.Count);
        Assert.Single(versions.Select(v => (v.Chat.Id, v.MessageId)).Distinct());
        Assert.Null(versions[0].EditedAt);
        Assert.All(versions.Skip(1), v => Assert.True(v.EditedAt > v.SentAt));
        Assert.Equal("Полив два раза в неделю, вечером.", Latest(versions).Text);
    }

    [Fact]
    public void AnAlbumIsSeveralMessagesWithOneMark()
    {
        var parts = Messages("album");

        Assert.Equal([121, 120, 122], parts.Select(p => p.MessageId));
        Assert.NotNull(Assert.Single(parts.Select(p => p.AlbumId).Distinct()));
        Assert.All(parts, p => Assert.Equal(("photo", 1280, 853), (p.Media!.Kind, p.Media.Width, p.Media.Height)));
        Assert.Equal("Три грядки", parts[1].Text);
        Assert.Equal("italic", Assert.Single(parts[1].Entities).Type);
        Assert.Equal([false, false, true], parts.Select(p => p.Media!.Spoiler));
    }

    [Fact]
    public void EveryFileIsDescribedAndUnknownContentStillArrives()
    {
        var messages = Messages("media");

        Assert.Equal(
            ["video", "animation", "document", "audio", "voice", "video_note", null, null], messages.Select(m => m.Media?.Kind));
        var video = messages[0].Media!;
        Assert.Equal(
            ("fixture-file-video", "fixture-video", 314572800L, "video/mp4", "obrezka.mp4", 754),
            (video.FileId, video.FileUniqueId, video.Size, video.MimeType, video.FileName, video.DurationSeconds));
        Assert.Equal((384, 384), (messages[5].Media!.Width, messages[5].Media!.Height));
        var poll = messages[6].Poll!;
        Assert.Equal(("Что сажаем?", true, false), (poll.Question, poll.Anonymous, poll.Multiple));
        Assert.Equal(["Чеснок", "Лук"], poll.Options);
        Assert.Empty(messages[6].OtherContent);
        Assert.Equal((137, string.Empty, 0), (messages[7].MessageId, messages[7].Text, messages[7].OtherContent.Count));
    }

    [Fact]
    public void ACommentLeadsToItsPostAndAnAnswerToItsComment()
    {
        var messages = Messages("comments");

        // The bot's comment and the note about a new member are not here.
        Assert.Equal([140, 201, 202, 203, 203], messages.Select(m => m.MessageId));
        var copy = messages[1];
        Assert.Equal(new TelegramForward(TelegramScenario.ChannelId, 140, Automatic: true), copy.Forward);
        Assert.Equal((TelegramScenario.GroupId, TelegramChatKind.Group), (copy.Chat.Id, copy.Chat.Kind));
        var comment = messages[2];
        Assert.Equal((copy.MessageId, copy.MessageId), (comment.ThreadId, comment.ReplyToMessageId));
        Assert.Equal(new TelegramSender(TelegramSenderKind.Person, 7100000002, "Читатель", "chitatel_fixture"), comment.Sender);
        Assert.Equal((copy.MessageId, comment.MessageId), (messages[3].ThreadId, messages[3].ReplyToMessageId));
        Assert.Equal("Гость Вымышленный", messages[3].Sender!.Name);
        Assert.Equal("А осенью чем?", messages[4].Text);
    }

    [Fact]
    public void AChannelAndAnAnonymousAdministratorCommentAsChats()
    {
        var messages = Messages("channel-comment");

        Assert.Equal(
            [
                new TelegramSender(TelegramSenderKind.Chat, -1001000000009, "Соседний огород", "ogorod_fixture"),
                new TelegramSender(TelegramSenderKind.Chat, TelegramScenario.GroupId, "Записки садовника: обсуждение", null),
            ],
            messages.Take(2).Select(m => m.Sender!));
        Assert.Equal(new TelegramForward(-1001000000009, 77, Automatic: false), messages[2].Forward);
    }

    [Fact]
    public void RepeatedUpdatesHaveOneIdAndAnOldVersionDoesNotWin()
    {
        var events = Events("disorder");
        var versions = Messages("disorder");

        Assert.Equal(6, events.Count);
        Assert.Equal(4, events.Select(e => e.Id).Distinct().Count());
        Assert.Equal("Вторая редакция", versions[^1].Text);
        Assert.Equal("Третья редакция", Latest(versions).Text);
    }

    [Fact]
    public void TheBotsPlaceInAChatIsTold()
    {
        static (long, TelegramAccess)[] Changes(string scenario) =>
            [.. Events(scenario).Select(e => (TelegramAccessChanged)e.Message).Select(a => (a.Chat.Id, a.Access))];

        Assert.Equal(
            [(TelegramScenario.ChannelId, TelegramAccess.Administrator), (TelegramScenario.GroupId, TelegramAccess.Administrator)],
            Changes("access-granted"));
        Assert.Equal(
            [(TelegramScenario.GroupId, TelegramAccess.Member), (TelegramScenario.ChannelId, TelegramAccess.None)],
            Changes("access-lost"));
        Assert.Equal(7100000001, ((TelegramAccessChanged)Events("access-granted")[0].Message).ChangedBy.Id);
    }

    [Fact]
    public async Task TheFakeGatewayGivesAModulesTestTheEventsOfAScenario()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = new ServiceCollection().AddMassTransitTestHarness().BuildServiceProvider(validateScopes: true);
        var harness = services.GetRequiredService<ITestHarness>();
        await harness.Start();
        var gateway = new FakeTelegramGateway(harness.Bus, TestClock.Create());
        var request = Guid.NewGuid();

        await gateway.PlayAsync("album", ct);
        await gateway.RequestStatusAsync(request, ct);

        Assert.True(await harness.Published.Any<TelegramGatewayStatusReported>(m => m.Context.Message.RequestId == request, ct));
        var published = harness.Published.Select<TelegramMessageReceived>(ct).ToList();
        Assert.Equal([121, 120, 122], published.Select(m => m.Context.Message.MessageId));
        Assert.Equal(Events("album").Select(e => (Guid?)e.Id), published.Select(m => m.Context.MessageId));
    }

    private static IReadOnlyList<GatewayEvent> Events(string scenario) => TelegramScenario.Load(scenario).Events(TestClock.Start);

    private static List<TelegramMessageReceived> Messages(string scenario) =>
        [.. Events(scenario).Select(e => e.Message).Cast<TelegramMessageReceived>()];

    // As a consumer keeps the newest version it has seen.
    private static TelegramMessageReceived Latest(IEnumerable<TelegramMessageReceived> versions) =>
        versions.Aggregate((seen, next) => next.Supersedes(seen.RevisedAt, seen.UpdateId) ? next : seen);
}
