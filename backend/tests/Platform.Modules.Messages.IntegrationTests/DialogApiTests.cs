using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Modules.Identity;
using Platform.Realtime;
using Platform.Testing.Api;
using Platform.Testing.Containers;
using Platform.Testing.Realtime;

namespace Platform.Modules.Messages.IntegrationTests;

/// <summary>The Api host on PostgreSQL and Redis in Testcontainers, signed in by the test scheme.</summary>
public sealed class MessagesApi : IntegrationApiFactory
{
    public MessagesApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services =>
        {
            services.AddTestAuthentication();
            services.RemoveAll<IRealtimePublisher>();
            services.AddSingleton<IRealtimePublisher>(Events);
        });

    /// <summary>The realtime events the module sent, instead of a hub (E13-03).</summary>
    public RecordingPublisher Events { get; } = new();
}

/// <summary>E13-01 (ADR-0201): the rules of a new message and of the pair of a dialog.</summary>
public sealed class DialogRulesTests
{
    private static readonly Guid _me = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid _peer = Guid.Parse("00000000-0000-7000-8000-000000000002");

    [Fact]
    public void AMessageOfOneTo4000CharactersToAnotherAccountIsValid()
    {
        Assert.Empty(DialogEndpoints.Problems(_me, _peer, new MessageInput(" Привет ")));
        Assert.Empty(DialogEndpoints.Problems(_me, null, new MessageInput(new string('а', 4000))));
        Assert.Equal(["text"], DialogEndpoints.Problems(_me, _peer, new MessageInput(" \r\n ")).Keys);
        Assert.Equal(["text"], DialogEndpoints.Problems(_me, _peer, new MessageInput(null)).Keys);
        Assert.Equal(["text"], DialogEndpoints.Problems(_me, _peer, new MessageInput(new string('а', 4001))).Keys);
        // E13-04: pictures may go without text, up to four different ones.
        Guid[] four = [.. Enumerable.Range(0, DirectMessage.MaxImages).Select(_ => Guid.NewGuid())];
        Assert.Empty(DialogEndpoints.Problems(_me, _peer, new MessageInput(null, null, four)));
        Assert.Equal(["images"], DialogEndpoints.Problems(_me, _peer, new MessageInput("Да", null, [.. four, _me])).Keys);
        Assert.Equal(["images"], DialogEndpoints.Problems(_me, _peer, new MessageInput("Да", null, [_me, _me])).Keys);
        Assert.Equal(["accountId"], DialogEndpoints.Problems(_me, _me, new MessageInput("Привет")).Keys);
    }

    [Fact]
    public void TheTextKeepsItsLinesWithUnixEndsAndNoSpaceAround() =>
        Assert.Equal("Раз\n\nДва\nтри", DialogEndpoints.Normalize("\r\n Раз\r\n\r\nДва\rтри \n"));

    [Fact]
    public void BothOrdersOfAPairAreTheSameDialog()
    {
        Assert.Equal(Dialog.Pair(_me, _peer), Dialog.Pair(_peer, _me));
        var (first, second) = Dialog.Pair(_peer, _me);
        var dialog = new Dialog
        {
            Id = Guid.NewGuid(),
            FirstAccountId = first,
            SecondAccountId = second,
            CreatedAt = DateTimeOffset.UnixEpoch,
            LastMessageAt = DateTimeOffset.UnixEpoch,
        };
        Assert.Equal(_peer, dialog.PeerOf(_me));
        Assert.Equal(_me, dialog.PeerOf(_peer));
        Assert.False(dialog.HasParticipant(Guid.Empty));
    }

    [Fact]
    public void EachParticipantHasOwnReadMarkThatNeverGoesBack()
    {
        var (first, second) = Dialog.Pair(_me, _peer);
        var dialog = new Dialog
        {
            Id = Guid.NewGuid(),
            FirstAccountId = first,
            SecondAccountId = second,
            CreatedAt = DateTimeOffset.UnixEpoch,
            LastMessageAt = DateTimeOffset.UnixEpoch,
        };
        var later = DateTimeOffset.UnixEpoch.AddMinutes(5);
        dialog.MarkRead(_me, later);
        dialog.MarkRead(_me, DateTimeOffset.UnixEpoch);
        Assert.Equal(later, dialog.ReadUpToOf(_me));
        Assert.Null(dialog.ReadUpToOf(_peer));
    }

    [Fact]
    public void TheRowShowsAtMost200CharactersOfTheLastMessage()
    {
        Assert.Equal("Привет", DialogEndpoints.Preview("Привет"));
        Assert.Equal(DialogEndpoints.PreviewLength, DialogEndpoints.Preview(new string('а', 4000)).Length);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData(" @ ", null)]
    [InlineData(" @boris ", "boris")]
    [InlineData("  Анна \t  Ли ", "Анна Ли")]
    [InlineData("a@b", "a@b")]
    public void ASearchLosesOuterSpacesAndTheAtOfANickname(string? text, string? expected) =>
        Assert.Equal(expected, DialogEndpoints.NormalizeSearch(text));
}

/// <summary>
/// E13-01 (ADR-0201) on a real database: the first message makes the dialog of the pair, later ones from either side go
/// into the same dialog, the messages are read newest first by cursor, and no one but the two participants sees the
/// dialog or writes into it.
/// </summary>
public sealed class DialogApiTests(MessagesApi api) : IClassFixture<MessagesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _anna;
    private Guid _boris;
    private Guid _vera;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _anna = await SaveAccountAsync(1, "dm-anna@example.com");
        _boris = await SaveAccountAsync(2, "dm-boris@example.com");
        _vera = await SaveAccountAsync(3, "dm-vera@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheFirstMessageMakesTheDialogAndTheReplyGoesIntoIt()
    {
        var before = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/with/{_boris}", _anna);
        Assert.Equal(HttpStatusCode.NotFound, before.Status);
        Assert.Equal(DialogEndpoints.DialogNotFoundCode, before.Body.GetProperty("code").GetString());

        var first = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = " Привет!\r\nКак дела? " });
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var dialogId = first.Body.GetProperty("dialogId").GetGuid();
        Assert.Equal("Привет!\nКак дела?", first.Body.GetProperty("text").GetString());
        Assert.Equal(_anna, first.Body.GetProperty("senderAccountId").GetGuid());

        api.Time.Advance(TimeSpan.FromMinutes(1));
        var reply = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Отлично" });
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        Assert.Equal(dialogId, reply.Body.GetProperty("dialogId").GetGuid());

        api.Time.Advance(TimeSpan.FromMinutes(1));
        var third = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialogId}/messages", _anna, new { text = "Рада слышать" });
        Assert.Equal(HttpStatusCode.Created, third.Status);

        var byBoris = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/with/{_anna}", _boris);
        Assert.Equal(HttpStatusCode.OK, byBoris.Status);
        Assert.Equal(dialogId, byBoris.Body.GetProperty("id").GetGuid());
        Assert.Equal(_anna, byBoris.Body.GetProperty("peerAccountId").GetGuid());
        Assert.Equal(api.Time.GetUtcNow(), byBoris.Body.GetProperty("lastMessageAt").GetDateTimeOffset());
        var byAnna = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialogId}", _anna);
        Assert.Equal(_boris, byAnna.Body.GetProperty("peerAccountId").GetGuid());

        var page = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialogId}/messages", _boris);
        Assert.Equal(["Рада слышать", "Отлично", "Привет!\nКак дела?"], Texts(page.Body));
    }

    [Fact]
    public async Task TheMessagesComeNewestFirstPageByPageWithoutLossOrRepeat()
    {
        Guid dialogId = default;
        for (var i = 1; i <= 5; i++)
        {
            var sent = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = $"№{i}" });
            dialogId = sent.Body.GetProperty("dialogId").GetGuid();
            if (i != 3)
            {
                // №3 and №4 are sent at the same moment: the id orders them.
                api.Time.Advance(TimeSpan.FromSeconds(1));
            }
        }

        var texts = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var path = $"/api/v1/dialogs/{dialogId}/messages?limit=2" + (cursor is null ? string.Empty : $"&cursor={cursor}");
            var page = await SendAsync(HttpMethod.Get, path, _anna);
            Assert.Equal(HttpStatusCode.OK, page.Status);
            texts.AddRange(Texts(page.Body));
            cursor = page.Body.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(3, pages);
        // №3 and №4 share a moment: their order is that of their random ids, but neither is lost nor repeated.
        Assert.Equal("№5", texts[0]);
        Assert.Equal(["№3", "№4"], texts[1..3].Order(StringComparer.Ordinal));
        Assert.Equal(["№2", "№1"], texts[3..]);
        var broken = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialogId}/messages?cursor=nonsense", _anna);
        Assert.Equal(HttpStatusCode.BadRequest, broken.Status);
    }

    [Fact]
    public async Task OnlyTheParticipantsSeeTheDialogOrWriteIntoIt()
    {
        var sent = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Только нам" });
        var dialogId = sent.Body.GetProperty("dialogId").GetGuid();

        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, $"/api/v1/dialogs/{dialogId}", null),
                     (HttpMethod.Get, $"/api/v1/dialogs/{dialogId}/messages", null),
                     (HttpMethod.Post, $"/api/v1/dialogs/{dialogId}/messages", new { text = "Можно к вам?" }),
                     (HttpMethod.Post, $"/api/v1/dialogs/{dialogId}/read", null),
                 })
        {
            var byOutsider = await SendAsync(method, path, _vera, body);
            Assert.Equal(HttpStatusCode.NotFound, byOutsider.Status);
            Assert.Equal(DialogEndpoints.DialogNotFoundCode, byOutsider.Body.GetProperty("code").GetString());
            var byGuest = await SendAsync(method, path, null, body);
            Assert.Equal(HttpStatusCode.Unauthorized, byGuest.Status);
        }

        // Vera's own message to Anna makes another dialog, not an entry into Anna's dialog with Boris.
        var own = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _vera, new { text = "Привет" });
        Assert.NotEqual(dialogId, own.Body.GetProperty("dialogId").GetGuid());
        var page = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialogId}/messages", _anna);
        Assert.Equal(["Только нам"], Texts(page.Body));
    }

    [Fact]
    public async Task AnEmptyOrTooLongMessageAMessageToOneselfOrToNoOneIsRefused()
    {
        var empty = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.Status);
        Assert.True(empty.Body.GetProperty("errors").TryGetProperty("text", out _));
        var tooLong = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = new string('а', 4001) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.Status);
        var toSelf = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _anna, new { text = "Себе" });
        Assert.Equal(HttpStatusCode.BadRequest, toSelf.Status);
        Assert.True(toSelf.Body.GetProperty("errors").TryGetProperty("accountId", out _));
        var toNoOne = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{Guid.CreateVersion7()}/messages", _anna, new { text = "Есть кто?" });
        Assert.Equal(HttpStatusCode.NotFound, toNoOne.Status);
        Assert.Equal(DialogEndpoints.RecipientNotFoundCode, toNoOne.Body.GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/with/{_boris}", _anna)).Status);
    }

    [Fact]
    public async Task TheListGoesByActivityWithTheLastMessageAndTheUnreadOfEachDialog()
    {
        var fromAnna = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Привет" });
        var withAnna = fromAnna.Body.GetProperty("dialogId").GetGuid();
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var fromVera = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _vera, new { text = "Здравствуй" });
        var withVera = fromVera.Body.GetProperty("dialogId").GetGuid();
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var longText = new string('я', 300);
        await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{withAnna}/messages", _anna, new { text = longText });

        var list = await SendAsync(HttpMethod.Get, "/api/v1/dialogs", _boris);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        var rows = list.Body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([withAnna, withVera], rows.Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal(_anna, rows[0].GetProperty("peer").GetProperty("accountId").GetGuid());
        Assert.Equal(2, rows[0].GetProperty("unread").GetInt32());
        var last = rows[0].GetProperty("lastMessage");
        Assert.Equal(longText[..DialogEndpoints.PreviewLength], last.GetProperty("text").GetString());
        Assert.Equal(_anna, last.GetProperty("senderAccountId").GetGuid());
        Assert.Equal(api.Time.GetUtcNow(), rows[0].GetProperty("lastMessageAt").GetDateTimeOffset());
        Assert.Equal(1, rows[1].GetProperty("unread").GetInt32());
        Assert.Equal((3, 2), await UnreadAsync(_boris));

        // Anna wrote everything herself: nothing is unread for her.
        var annas = await SendAsync(HttpMethod.Get, "/api/v1/dialogs", _anna);
        Assert.Equal(0, annas.Body.GetProperty("items")[0].GetProperty("unread").GetInt32());
        Assert.Equal((0, 0), await UnreadAsync(_anna));

        // Boris answers Vera: her dialog goes up, and what he answered is read.
        api.Time.Advance(TimeSpan.FromMinutes(1));
        await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{withVera}/messages", _boris, new { text = "Привет, Вера" });
        list = await SendAsync(HttpMethod.Get, "/api/v1/dialogs", _boris);
        rows = list.Body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([withVera, withAnna], rows.Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal(0, rows[0].GetProperty("unread").GetInt32());
        Assert.Equal((2, 1), await UnreadAsync(_boris));
        Assert.Equal((1, 1), await UnreadAsync(_vera));

        // Boris reads Anna's dialog; her next message is unread again.
        var read = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{withAnna}/read", _boris);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Equal(0, read.Body.GetProperty("unread").GetInt32());
        Assert.Equal((0, 0), await UnreadAsync(_boris));
        api.Time.Advance(TimeSpan.FromMinutes(1));
        await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{withAnna}/messages", _anna, new { text = "Ещё одно" });
        Assert.Equal((1, 1), await UnreadAsync(_boris));
    }

    [Fact]
    public async Task TheListComesPageByPageWithoutLossOrRepeatAndOnlyToItsOwner()
    {
        foreach (var peer in new[] { _boris, _vera })
        {
            await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{peer}/messages", _anna, new { text = "Привет" });
            api.Time.Advance(TimeSpan.FromSeconds(1));
        }

        var first = await SendAsync(HttpMethod.Get, "/api/v1/dialogs?limit=1", _anna);
        var cursor = first.Body.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var second = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs?limit=1&cursor={cursor}", _anna);
        Assert.Equal(_vera, first.Body.GetProperty("items")[0].GetProperty("peer").GetProperty("accountId").GetGuid());
        Assert.Equal(_boris, second.Body.GetProperty("items")[0].GetProperty("peer").GetProperty("accountId").GetGuid());
        Assert.Equal(JsonValueKind.Null, second.Body.GetProperty("nextCursor").ValueKind);

        Assert.Equal(1, (await SendAsync(HttpMethod.Get, "/api/v1/dialogs", _vera)).Body.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/v1/dialogs?cursor=nonsense", _anna)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/dialogs", null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/dialogs/unread", null)).Status);
        var unknown = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{Guid.CreateVersion7()}/read", _anna);
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
    }

    private async Task<(int Unread, int Dialogs)> UnreadAsync(Guid account)
    {
        var unread = await SendAsync(HttpMethod.Get, "/api/v1/dialogs/unread", account);
        Assert.Equal(HttpStatusCode.OK, unread.Status);
        return (unread.Body.GetProperty("unread").GetInt32(), unread.Body.GetProperty("dialogs").GetInt32());
    }

    private static string[] Texts(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("text").GetString()!).ToArray();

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
