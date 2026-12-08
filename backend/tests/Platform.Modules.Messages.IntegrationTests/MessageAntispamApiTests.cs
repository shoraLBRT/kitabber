using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Messages.IntegrationTests;

/// <summary>E13-09 (ADR-0218): the rules of the antispam of messages without a database.</summary>
public sealed class MessageAntispamRulesTests
{
    private const string _offer = "Заработок от 5000 рублей в день, пишите мне прямо сейчас!";

    private static string? Print(string text) => MessageSpam.FingerprintOf(text, AntispamLimits.Default.DuplicateMinLength);

    [Fact]
    public void AVariationOfTheTextIsTheSameText()
    {
        Assert.NotNull(Print(_offer));
        Assert.Equal(Print(_offer), Print("  ЗАРАБОТОК от 5000 рублей,\nв день — пишите мне прямо сейчас!!! 🔥"));
        // Latin letters that look like the Cyrillic ones.
        Assert.Equal(Print(_offer), Print(_offer.Replace('о', 'o').Replace('е', 'e')));
        Assert.NotEqual(Print(_offer), Print("Завтра собираемся у входа в парк, приходите к пяти вечера"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Привет")]
    [InlineData("Спасибо!")]
    [InlineData("Спасибо.Пока")]
    [InlineData("🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥🔥")]
    public void AShortOrdinaryTextIsNotCompared(string text) => Assert.Null(Print(text));

    [Theory]
    [InlineData("Жми bit.ly/abc")]
    [InlineData("https://spam.example")]
    [InlineData("казино.рф")]
    public void AShortTextWithALinkIsCompared(string text) => Assert.NotNull(Print(text));

    [Fact]
    public void TheLimitsComeFromTheSettingsAndAWrongValueStopsTheHost()
    {
        Assert.Equal(new MessageLimits(10, 5, 1440), MessageAntispamSettings.ReadLimits(Configuration()));
        Assert.Equal(
            new MessageLimits(0, 7, 60),
            MessageAntispamSettings.ReadLimits(Configuration(
                (MessageAntispamSettings.NewDialogsPerDayKey, "0"),
                (MessageAntispamSettings.RepeatRecipientsKey, "7"),
                (MessageAntispamSettings.RepeatWindowMinutesKey, "60"))));
        foreach (var (key, value) in new[]
                 {
                     (MessageAntispamSettings.NewDialogsPerDayKey, "-1"),
                     (MessageAntispamSettings.RepeatRecipientsKey, "many"),
                     (MessageAntispamSettings.RepeatWindowMinutesKey, "0"),
                 })
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => MessageAntispamSettings.ReadLimits(Configuration((key, value))));
            Assert.Contains(key, error.Message, StringComparison.Ordinal);
        }
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, (string?)v.Value)))
            .Build();
}

/// <summary>The API host with small limits of messages and the comparison of texts on (the test default turns it off).</summary>
public sealed class MessageAntispamApi : IntegrationApiFactory
{
    public MessageAntispamApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        WithModule(services => services.AddTestAuthentication());
        WithSetting(AntispamSettings.DuplicateMinLengthKey, "30");
        WithSetting(AntispamSettings.PremoderatedPostsKey, "2");
        WithSetting(MessageAntispamSettings.NewDialogsPerDayKey, "4");
        WithSetting(MessageAntispamSettings.RepeatRecipientsKey, "2");
    }
}

/// <summary>
/// E13-09 (ADR-0218) on a real database: a new account starts four dialogs a day; the same text goes to two people, the
/// third is refused and the mailing is one item of the moderators' queue with nothing of the correspondence in it.
/// </summary>
public sealed class MessageAntispamApiTests(MessageAntispamApi api) : IClassFixture<MessageAntispamApi>, IAsyncLifetime
{
    private const string _offer = "Заработок от 5000 рублей в день, пишите мне прямо сейчас!";

    private readonly Guid[] _people = new Guid[8];
    private HttpClient _client = null!;
    private Guid _sender;
    private Guid _moderator;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _sender = await SaveAccountAsync(1, "spam-sender@example.com");
        _moderator = await SaveAccountAsync(2, "spam-moderator@example.com");
        for (var i = 0; i < _people.Length; i++)
        {
            _people[i] = await SaveAccountAsync(10 + i, $"spam-reader-{i}@example.com");
        }

        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountRoles>()
            .GrantAsync(_moderator, Roles.Moderator, RoleChange.ByCommand, Ct);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ANewAccountStartsOnlySoManyDialogsADay()
    {
        var first = await WriteAsync(_sender, _people[0], "Привет 0");
        for (var i = 1; i < 4; i++)
        {
            await WriteAsync(_sender, _people[i], $"Привет {i}");
        }

        var refused = await ToAsync(_sender, _people[4], "Привет 4");
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(MessageAntispam.NewDialogsCode, refused.Body.GetProperty("code").GetString());
        // The refused message leaves no empty dialog behind.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/with/{_sender}", _people[4])).Status);

        // The dialogs already started and an answer to someone who wrote first are not new ones.
        await WriteAsync(_sender, _people[0], "Как дела?");
        await WriteAsync(_people[5], _sender, "Здравствуйте");
        await WriteAsync(_sender, _people[5], "И вам здравствуйте");

        // Deleting the messages gives no dialogs back.
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, PathOf(first), _sender)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await ToAsync(_sender, _people[4], "Привет 4")).Status);

        // It is a limit, not spam: the moderators have nothing to look at.
        Assert.Empty(await QueueAsync());
        api.Time.Advance(TimeSpan.FromHours(24));
        await WriteAsync(_sender, _people[4], "Привет 4");
    }

    [Fact]
    public async Task AnAccountWhosePostsPassedIsNotLimited()
    {
        var posts = new[] { Published(), Published() };
        await api.SaveAsync<PostsDbContext>(posts);
        var waiting = ReviewItem.Pending(
            SpamContentKinds.Post, posts[1].Id, posts[1].Id, _sender, "Пост", ["premoderation"], held: true, api.Time.GetUtcNow());
        await api.SaveAsync<ModerationDbContext>(waiting);
        for (var i = 0; i < 4; i++)
        {
            await WriteAsync(_sender, _people[i], $"Привет {i}");
        }

        // A post that waits for a moderator has not passed yet.
        Assert.Equal(HttpStatusCode.Forbidden, (await ToAsync(_sender, _people[4], "Привет 4")).Status);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Post, $"/api/v1/moderation/review/{waiting.Id}/approve", _moderator)).Status);
        await WriteAsync(_sender, _people[4], "Привет 4");
        await WriteAsync(_sender, _people[5], "Привет 5");
    }

    [Fact]
    public async Task DialogsStartedAtOnceDoNotPassTheLimit()
    {
        var answers = await Task.WhenAll(_people.Select((p, i) => ToAsync(_sender, p, $"Привет {i}")));
        Assert.Equal(4, answers.Count(a => a.Status == HttpStatusCode.Created));
        Assert.Equal(4, answers.Count(a => a.Status == HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task TheSameTextToManyPeopleIsRefusedAndIsOneItemOfTheQueue()
    {
        var start = api.Time.GetUtcNow();
        await WriteAsync(_sender, _people[0], _offer);
        var answer = await WriteAsync(_people[0], _sender, "Не пишите мне больше, у меня больная мама");
        api.Time.Advance(TimeSpan.FromMinutes(5));
        var key = Guid.NewGuid();
        await WriteAsync(_sender, _people[1], _offer, key);
        api.Time.Advance(TimeSpan.FromMinutes(5));

        var refused = await ToAsync(_sender, _people[2], _offer.ToUpperInvariant() + "!!");
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(MessageAntispam.RepeatedTextCode, refused.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await ToAsync(_sender, _people[3], _offer)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/with/{_sender}", _people[2])).Status);

        // A retry of a message already kept is that message; the same text to the same person is no new recipient.
        Assert.Equal(HttpStatusCode.OK, (await ToAsync(_sender, _people[1], _offer, key)).Status);
        await WriteAsync(_sender, _people[1], _offer);
        // Another text goes, and another person may write the same one.
        await WriteAsync(_sender, _people[2], "Здравствуйте, у меня вопрос о вашем посте про карты");
        await WriteAsync(_people[4], _people[5], _offer);

        var item = Assert.Single(await QueueAsync());
        Assert.Equal(SpamContentKinds.Message, item.GetProperty("contentKind").GetString());
        Assert.Equal(_sender, item.GetProperty("authorAccountId").GetGuid());
        Assert.Equal([MessageSpam.Reason], item.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        var mailing = item.GetProperty("mailing");
        Assert.Equal(2, mailing.GetProperty("recipients").GetInt32());
        Assert.Equal(start, mailing.GetProperty("firstSentAt").GetDateTimeOffset(), TimeSpan.FromMilliseconds(1));
        Assert.Equal(start.AddMinutes(5), mailing.GetProperty("lastSentAt").GetDateTimeOffset(), TimeSpan.FromMilliseconds(1));

        // The moderator sees the text and the sender, not the dialogs, the recipients or their answers.
        var card = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/review/{item.GetProperty("id").GetGuid()}", _moderator);
        Assert.Equal(_offer.ToUpperInvariant() + "!!", card.Body.GetProperty("text").GetString());
        var raw = card.Body.GetRawText();
        Assert.DoesNotContain("мама", raw, StringComparison.Ordinal);
        Assert.All(_people, p => Assert.DoesNotContain(p.ToString(), raw, StringComparison.Ordinal));
        var dialog = answer.GetProperty("dialogId").GetGuid();
        Assert.DoesNotContain(dialog.ToString(), raw, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialog}/messages", _moderator)).Status);
        // The queue is the moderators' only.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/moderation/review", _sender)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/moderation/review", null)).Status);
    }

    [Fact]
    public async Task AMailingOnceDecidedIsNotQueuedAgainUntilItStartsAnew()
    {
        await MailAsync();
        var path = $"/api/v1/moderation/review/{Assert.Single(await QueueAsync()).GetProperty("id").GetGuid()}";
        var hidden = await SendAsync(HttpMethod.Post, path + "/hide", _moderator);
        Assert.Equal(HttpStatusCode.Conflict, hidden.Status);
        Assert.Equal(AntispamEndpoints.ReviewNotApplicableCode, hidden.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, path + "/reject", _moderator)).Status);

        Assert.Equal(HttpStatusCode.Forbidden, (await ToAsync(_sender, _people[2], _offer)).Status);
        Assert.Empty(await QueueAsync());
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var line = Assert.Single(await scope.ServiceProvider.GetRequiredService<ModerationDbContext>().Journal.ToListAsync(Ct));
            Assert.Equal(
                ("review_message", JournalAction.Rejected, "spam", _sender, (Guid?)null),
                (line.Kind, line.Action, line.Reason, line.AuthorAccountId, line.PostId));
        }

        // The same mailing a day later is a new one.
        api.Time.Advance(TimeSpan.FromHours(24));
        await MailAsync();
        Assert.Single(await QueueAsync());
    }

    [Fact]
    public async Task AMailingApprovedAsNoSpamOnlyLeavesTheQueue()
    {
        await MailAsync();
        var id = Assert.Single(await QueueAsync()).GetProperty("id").GetGuid();
        var path = $"/api/v1/moderation/review/{id}/approve";
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, path, _sender)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, path, _moderator)).Status);
        Assert.Empty(await QueueAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await ToAsync(_sender, _people[2], _offer)).Status);
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task AChangedMessageIsCountedAndDeletingOneGivesNothingBack()
    {
        var first = await WriteAsync(_sender, _people[0], "Раз");
        var second = await WriteAsync(_sender, _people[1], "Два");
        var third = await WriteAsync(_sender, _people[2], "Три");
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(first, _offer)).Status);
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(second, _offer)).Status);

        // Neither changing the text back nor deleting the message makes the recipient not have got it.
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(first, "Раз")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, PathOf(second), _sender)).Status);

        var refused = await EditAsync(third, _offer);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(MessageAntispam.RepeatedTextCode, refused.Body.GetProperty("code").GetString());
        var kept = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{third.GetProperty("dialogId").GetGuid()}/messages", _people[2]);
        Assert.Equal("Три", Assert.Single(kept.Body.GetProperty("items").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(2, Assert.Single(await QueueAsync()).GetProperty("mailing").GetProperty("recipients").GetInt32());
    }

    [Fact]
    public async Task TheSameTextSentAtOnceDoesNotPassTheLimitAndIsQueuedOnce()
    {
        var answers = await Task.WhenAll(_people.Select(p => ToAsync(_sender, p, _offer)));
        Assert.Equal(2, answers.Count(a => a.Status == HttpStatusCode.Created));
        Assert.Equal(6, answers.Count(a => a.Status == HttpStatusCode.Forbidden));
        Assert.Single(await QueueAsync());
    }

    [Fact]
    public async Task RetriesAtOnceOfTheLastAllowedMessageAreThatMessage()
    {
        await WriteAsync(_sender, _people[0], _offer);
        var key = Guid.NewGuid();
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ToAsync(_sender, _people[1], _offer, key)));
        Assert.Single(answers, a => a.Status == HttpStatusCode.Created);
        Assert.Equal(3, answers.Count(a => a.Status == HttpStatusCode.OK));
        Assert.Single(answers.Select(a => a.Body.GetProperty("id").GetGuid()).Distinct());
    }

    [Fact]
    public async Task AShortOrdinaryTextGoesToEveryoneAndKeepsNoTrace()
    {
        for (var i = 0; i < 4; i++)
        {
            await WriteAsync(_sender, _people[i], "Спасибо!");
        }

        Assert.Empty(await QueueAsync());
        Assert.Equal(0, await SentTextsAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await ToAsync(_sender, _people[0], "  ")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_people[0]}/messages", null, new { text = _offer })).Status);
    }

    [Fact]
    public async Task TheFingerprintsOlderThanTheWindowGoWithTheNextMessage()
    {
        await MailAsync();
        Assert.Equal(2, await SentTextsAsync());
        api.Time.Advance(TimeSpan.FromHours(24));
        await WriteAsync(_people[0], _people[1], "Здравствуйте, у меня вопрос о вашем посте про карты");
        Assert.Equal(1, await SentTextsAsync());
    }

    // The text to the two people who may get it, and to a third.
    private async Task MailAsync()
    {
        await WriteAsync(_sender, _people[0], _offer);
        await WriteAsync(_sender, _people[1], _offer);
        Assert.Equal(HttpStatusCode.Forbidden, (await ToAsync(_sender, _people[2], _offer)).Status);
    }

    private Post Published()
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(_sender, Guid.CreateVersion7(now), "Пост", PostFactory.Body("Текст"), now);
        post.Publish(now);
        return post;
    }

    private async Task<int> SentTextsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MessagesDbContext>().SentTexts.CountAsync(Ct);
    }

    private async Task<JsonElement[]> QueueAsync()
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review", _moderator);
        Assert.Equal(HttpStatusCode.OK, status);
        return [.. body.GetProperty("items").EnumerateArray()];
    }

    private static string PathOf(JsonElement message) =>
        $"/api/v1/dialogs/{message.GetProperty("dialogId").GetGuid()}/messages/{message.GetProperty("id").GetGuid()}";

    private Task<(HttpStatusCode Status, JsonElement Body)> EditAsync(JsonElement message, string text) =>
        SendAsync(HttpMethod.Patch, PathOf(message), _sender, new { text });

    private Task<(HttpStatusCode Status, JsonElement Body)> ToAsync(Guid from, Guid to, string text, Guid? clientId = null) =>
        SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{to}/messages", from, new { text, clientId });

    private async Task<JsonElement> WriteAsync(Guid from, Guid to, string text, Guid? clientId = null)
    {
        var (status, body) = await ToAsync(from, to, text, clientId);
        Assert.Equal(HttpStatusCode.Created, status);
        return body;
    }

    private async Task<Guid> SaveAccountAsync(int number, string email)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(number)),
            CreatedAt = api.Time.GetUtcNow(),
        };
        account.ConfirmEmail(email, email, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, Guid? account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}
