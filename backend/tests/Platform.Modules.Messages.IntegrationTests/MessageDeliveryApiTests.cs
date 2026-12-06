using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Identity;
using Platform.Realtime;
using Platform.Testing.Api;

namespace Platform.Modules.Messages.IntegrationTests;

/// <summary>
/// E13-03 (ADR-0203): a new message reaches both participants as the realtime event <c>messages.sent</c> in their
/// account topics; reading a dialog tells the reader's other tabs (<c>dialogs.read</c>); a message sent again with the
/// same key after a lost answer is not added twice.
/// </summary>
public sealed class MessageDeliveryApiTests(MessagesApi api) : IClassFixture<MessagesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _anna;
    private Guid _boris;
    private Guid _vera;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Events.Clear();
        _client = api.CreateClient();
        _anna = await SaveAccountAsync(1, "live-anna@example.com");
        _boris = await SaveAccountAsync(2, "live-boris@example.com");
        _vera = await SaveAccountAsync(3, "live-vera@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ANewMessageIsSentToThePagesOfBothParticipants()
    {
        var first = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Привет" });
        var dialogId = first.Body.GetProperty("dialogId").GetGuid();
        var reply = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialogId}/messages", _boris, new { text = "Привет!" });

        var events = api.Events.Published;
        Assert.All(events, e => Assert.Equal(MessageEvents.SentType, e.Type));
        Assert.Equal(
            new HashSet<RealtimeTopic> { RealtimeTopic.Account(_anna), RealtimeTopic.Account(_boris) },
            events.Take(2).Select(e => e.Topic).ToHashSet());
        Assert.Equal(4, events.Count);
        Assert.DoesNotContain(events, e => e.Topic == RealtimeTopic.Account(_vera));

        var data = JsonSerializer.SerializeToElement(events[^1].Data, JsonSerializerOptions.Web);
        Assert.Equal(reply.Body.GetProperty("id").GetGuid(), data.GetProperty("id").GetGuid());
        Assert.Equal(dialogId, data.GetProperty("dialogId").GetGuid());
        Assert.Equal(_boris, data.GetProperty("senderAccountId").GetGuid());
        Assert.Equal("Привет!", data.GetProperty("text").GetString());
    }

    [Fact]
    public async Task ARefusedMessageSendsNothing()
    {
        var empty = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.Status);
        var emptyKey = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Да", clientId = Guid.Empty });
        Assert.Equal(HttpStatusCode.BadRequest, emptyKey.Status);
        Assert.True(emptyKey.Body.GetProperty("errors").TryGetProperty("clientId", out _));

        Assert.Empty(api.Events.Published);
    }

    [Fact]
    public async Task AMessageSentAgainWithTheSameKeyIsKeptOnce()
    {
        var key = Guid.CreateVersion7();
        var first = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Один раз", clientId = key });
        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal(key, first.Body.GetProperty("clientId").GetGuid());
        var dialogId = first.Body.GetProperty("dialogId").GetGuid();

        // The answer was lost: the page sends the same message again, both ways.
        api.Time.Advance(TimeSpan.FromSeconds(5));
        var again = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Один раз", clientId = key });
        var againToDialog = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/{dialogId}/messages", _anna, new { text = "Один раз", clientId = key });
        foreach (var repeated in new[] { again, againToDialog })
        {
            Assert.Equal(HttpStatusCode.OK, repeated.Status);
            Assert.Equal(first.Body.GetProperty("id").GetGuid(), repeated.Body.GetProperty("id").GetGuid());
            Assert.Equal(
                first.Body.GetProperty("sentAt").GetDateTimeOffset(), repeated.Body.GetProperty("sentAt").GetDateTimeOffset());
        }

        var page = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialogId}/messages", _boris);
        Assert.Single(page.Body.GetProperty("items").EnumerateArray());
        Assert.Equal(2, api.Events.Published.Count);
        Assert.Equal(1, (await SendAsync(HttpMethod.Get, "/api/v1/dialogs/unread", _boris)).Body.GetProperty("unread").GetInt32());

        // Another sender may use the same key: keys are per sender.
        var byBoris = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/{dialogId}/messages", _boris, new { text = "Ответ", clientId = key });
        Assert.Equal(HttpStatusCode.Created, byBoris.Status);
    }

    [Fact]
    public async Task TheSameKeyInAnotherDialogIsAConflict()
    {
        var key = Guid.CreateVersion7();
        await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Борису", clientId = key });
        var toVera = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_vera}/messages", _anna, new { text = "Вере" });
        var veraDialog = toVera.Body.GetProperty("dialogId").GetGuid();

        var reused = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/{veraDialog}/messages", _anna, new { text = "Вере", clientId = key });
        Assert.Equal(HttpStatusCode.Conflict, reused.Status);
        Assert.Equal(DialogEndpoints.ClientIdReusedCode, reused.Body.GetProperty("code").GetString());
        var reusedByAccount = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_vera}/messages", _anna, new { text = "Вере", clientId = key });
        Assert.Equal(HttpStatusCode.Conflict, reusedByAccount.Status);
    }

    [Fact]
    public async Task ReadingADialogTellsTheReadersOtherPages()
    {
        var sent = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Прочти" });
        var dialogId = sent.Body.GetProperty("dialogId").GetGuid();
        api.Events.Clear();
        // The dialog's header names the other participant: without a personal blog, by account only.
        var dialog = await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialogId}", _boris);
        Assert.Equal(_anna, dialog.Body.GetProperty("peer").GetProperty("accountId").GetGuid());
        Assert.Equal(JsonValueKind.Null, dialog.Body.GetProperty("peer").GetProperty("name").ValueKind);

        var read = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialogId}/read", _boris);
        Assert.Equal(HttpStatusCode.OK, read.Status);

        var e = Assert.Single(api.Events.Published);
        Assert.Equal(RealtimeTopic.Account(_boris), e.Topic);
        Assert.Equal(MessageEvents.ReadType, e.Type);
        Assert.Equal(new DialogReadEvent(dialogId, 0, 0), e.Data);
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
