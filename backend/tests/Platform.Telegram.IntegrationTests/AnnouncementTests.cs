using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway;
using Platform.Telegram.Gateway.Announcements;
using Platform.Telegram.Gateway.Limits;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// E19-19 (FR-TG-8, ADR-0257): the gateway's side of an announcement. Its text is the post's title, excerpt and link, with
/// nothing of the post read as markup; Telegram's «wait» (429 and <c>retry_after</c>, ADR-0003, Ф11) is waited out; the
/// bot's own message is never passed on as a new post, even when Telegram tells of it before the send has ended.
/// </summary>
public sealed class AnnouncementTests : IDisposable
{
    private const long _channel = -1001000000204;

    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _services.Dispose();

    [Fact]
    public void TheTextIsTitleExcerptAndLinkWithThePostsMarkupEscaped()
    {
        var html = AnnouncementText.Html(Command("Сад <b>&</b> огород", "Поливаем <i>вечером</i>."));

        Assert.Equal(
            "<b>Сад &lt;b&gt;&amp;&lt;/b&gt; огород</b>\n\nПоливаем &lt;i&gt;вечером&lt;/i&gt;.\n\n"
                + "<a href=\"https://example.org/u/-/1\">Читать полностью</a>",
            html);
    }

    [Fact]
    public void APostWithoutTitleOrExcerptIsAnnouncedByItsLinkAndALongTitleIsCut()
    {
        Assert.Equal(
            "<a href=\"https://example.org/u/-/1\">Читать полностью</a>", AnnouncementText.Html(Command(string.Empty, " ")));

        var title = new string('а', AnnouncementText.TitleLimit + 10);
        var html = AnnouncementText.Html(Command(title, string.Empty));
        Assert.StartsWith($"<b>{new string('а', AnnouncementText.TitleLimit - 1)}…</b>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TelegramsWaitIsWaitedOutAndTheMessageRemembered()
    {
        var announcer = new ScriptedAnnouncer(
            new TelegramUnavailableException(TelegramUnavailableException.RateLimited, TimeSpan.FromMilliseconds(20)), 77);
        var own = new OwnMessages(TimeProvider.System);
        var sink = new ListSink();

        await new AnnounceConsumer(announcer, own, Limiter(), sink, TimeProvider.System).AnswerAsync(Command("Т", "В"), Ct);

        Assert.Equal(2, announcer.Calls);
        var sent = Assert.IsType<TelegramAnnouncementSent>(Assert.Single(sink.Events).Message);
        Assert.Equal((_channel, 77), (sent.ChannelId, sent.MessageId));
        Assert.True(await own.IsOwnAsync(_channel, 77, Ct));
        Assert.False(await own.IsOwnAsync(_channel, 78, Ct));
    }

    [Fact]
    public async Task ARefusedAnnouncementIsAnsweredWithItsReason()
    {
        var announcer = new ScriptedAnnouncer(new TelegramAnnouncementRefusedException(TelegramAnnouncementFailure.NoAccess));
        var sink = new ListSink();

        await new AnnounceConsumer(announcer, new OwnMessages(TimeProvider.System), Limiter(), sink, TimeProvider.System)
            .AnswerAsync(Command("Т", "В"), Ct);

        var notSent = Assert.IsType<TelegramAnnouncementNotSent>(Assert.Single(sink.Events).Message);
        Assert.Equal(TelegramAnnouncementFailure.NoAccess, notSent.Failure);
    }

    [Fact]
    public async Task ANewPostOfTheChannelWaitsForTheSendOnItsWay()
    {
        var own = new OwnMessages(TimeProvider.System);
        var sending = own.Sending(_channel);

        var asked = own.IsOwnAsync(_channel, 90, Ct);
        var other = await own.IsOwnAsync(_channel - 1, 90, Ct);
        Assert.False(asked.IsCompleted);
        own.Sent(_channel, 90);
        sending.Dispose();

        Assert.True(await asked);
        Assert.False(other);
        Assert.False(await own.IsOwnAsync(_channel, 91, Ct));
    }

    private SendLimiter Limiter() => new(
        new GatewayState(
            new GatewayLimitsTests.FakeUpdateSourceStub(), TimeProvider.System, _services.GetRequiredService<IMeterFactory>()),
        TimeProvider.System);

    private static SendTelegramAnnouncement Command(string title, string excerpt) =>
        new(Guid.NewGuid(), _channel, title, excerpt, new Uri("https://example.org/u/-/1"), "Читать полностью");


    private sealed class ScriptedAnnouncer(params object[] answers) : ITelegramAnnouncer
    {
        public int Calls { get; private set; }

        public Task<int> SendAsync(SendTelegramAnnouncement command, CancellationToken ct) =>
            answers[Calls++] switch
            {
                Exception error => throw error,
                int message => Task.FromResult(message),
                _ => throw new InvalidOperationException(),
            };
    }

    private sealed class ListSink : IEventSink
    {
        public List<GatewayEvent> Events { get; } = [];

        public Task DeliverAsync(GatewayEvent gatewayEvent, CancellationToken ct)
        {
            Events.Add(gatewayEvent);
            return Task.CompletedTask;
        }
    }
}
