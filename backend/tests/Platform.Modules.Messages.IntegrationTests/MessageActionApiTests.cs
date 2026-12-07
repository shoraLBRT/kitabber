using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;
using Platform.Realtime;
using Platform.Testing.Api;
using SkiaSharp;

namespace Platform.Modules.Messages.IntegrationTests;

/// <summary>E13-05 (ADR-0216): the time of a change always grows, so the pages know the later version.</summary>
public sealed class MessageEditRulesTests
{
    [Fact]
    public void EveryChangeIsLaterThanTheOneBeforeWhateverTheClockSays()
    {
        var sent = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var message = new DirectMessage
        {
            Id = Guid.CreateVersion7(sent),
            DialogId = Guid.CreateVersion7(sent),
            SenderAccountId = Guid.CreateVersion7(sent),
            Text = "Раз",
            SentAt = sent,
        };
        Assert.Null(message.EditedAt);
        Assert.Equal(sent.AddHours(24), message.EditableUntil);

        message.Edit("Два", sent.AddMinutes(1));
        Assert.Equal(sent.AddMinutes(1), message.EditedAt);
        message.Edit("Три", sent.AddSeconds(30));
        Assert.Equal("Три", message.Text);
        Assert.Equal(sent.AddMinutes(1).AddMicroseconds(1), message.EditedAt);
    }
}

/// <summary>
/// E13-05 (ADR-0216) on a real database: the sender changes the text of a message for a day and deletes it at any time;
/// both participants' pages are told; a deleted message leaves nothing behind that could bring it back, its pictures stop
/// opening, the list and the counters follow; no one else can do either or learn anything from trying.
/// </summary>
public sealed class MessageActionApiTests(MessagesApi api) : IClassFixture<MessagesApi>, IAsyncLifetime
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
        _anna = await SaveAccountAsync(1, "act-anna@example.com");
        _boris = await SaveAccountAsync(2, "act-boris@example.com");
        _vera = await SaveAccountAsync(3, "act-vera@example.com");
        api.Events.Clear();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AChangedTextReachesTheOtherSideMarkedAsEdited()
    {
        var sent = await WriteAsync("Встреча в пять");
        Assert.Equal(JsonValueKind.Null, sent.Body.GetProperty("editedAt").ValueKind);
        Assert.Equal(sent.Body.GetProperty("sentAt").GetDateTimeOffset().AddHours(24), sent.Body.GetProperty("editableUntil").GetDateTimeOffset());
        Assert.Equal(1, await UnreadAsync(_boris));
        api.Events.Clear();
        api.Time.Advance(TimeSpan.FromMinutes(5));

        var edited = await SendAsync(HttpMethod.Patch, sent.Path, _anna, new { text = "  Встреча\r\nв шесть " });
        Assert.Equal(HttpStatusCode.OK, edited.Status);
        Assert.Equal("Встреча\nв шесть", edited.Body.GetProperty("text").GetString());

        var events = api.Events.Published;
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(MessageEvents.EditedType, e.Type));
        Assert.Equal([_anna, _boris], events.Select(e => e.Topic).Select(Account).Order());
        Assert.All(events, e => Assert.Equal("Встреча\nв шесть", ((MessageView)e.Data!).Text));

        var seen = Assert.Single(await MessagesAsync(sent.Dialog, _boris));
        Assert.Equal("Встреча\nв шесть", seen.GetProperty("text").GetString());
        Assert.Equal(api.Time.GetUtcNow(), seen.GetProperty("editedAt").GetDateTimeOffset(), TimeSpan.FromMilliseconds(1));
        Assert.Equal(sent.Body.GetProperty("sentAt").GetDateTimeOffset(), seen.GetProperty("sentAt").GetDateTimeOffset());
        // The list shows the new text; a change is not a new message for the counter.
        Assert.Equal("Встреча\nв шесть", (await RowAsync(_boris)).GetProperty("lastMessage").GetProperty("text").GetString());
        Assert.Equal(1, await UnreadAsync(_boris));

        // The same text again (a retry after a lost answer) changes nothing and tells no one.
        api.Events.Clear();
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var again = await SendAsync(HttpMethod.Patch, sent.Path, _anna, new { text = "Встреча\nв шесть" });
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(seen.GetProperty("editedAt").GetString(), again.Body.GetProperty("editedAt").GetString());
        Assert.Empty(api.Events.Published);
    }

    [Fact]
    public async Task AChangeFollowsTheRulesOfSendingAndItsTime()
    {
        var sent = await WriteAsync("Текст");
        foreach (var text in new[] { null, " \n ", new string('а', DirectMessage.TextMaxLength + 1) })
        {
            var refused = await SendAsync(HttpMethod.Patch, sent.Path, _anna, new { text });
            Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
            Assert.True(refused.Body.GetProperty("errors").TryGetProperty("text", out _));
        }

        await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{_anna}", _boris);
        var blocked = await SendAsync(HttpMethod.Patch, sent.Path, _anna, new { text = "Другое" });
        Assert.Equal(HttpStatusCode.Forbidden, blocked.Status);
        Assert.Equal(MessageGate.RecipientBlockedCode, Code(blocked.Body));
        await SendAsync(HttpMethod.Delete, $"/api/v1/preferences/me/blocks/{_anna}", _boris);

        api.Time.Advance(DirectMessage.EditWindow);
        var late = await SendAsync(HttpMethod.Patch, sent.Path, _anna, new { text = "Другое" });
        Assert.Equal(HttpStatusCode.Forbidden, late.Status);
        Assert.Equal(MessageActionEndpoints.EditClosedCode, Code(late.Body));
        Assert.Equal("Текст", Assert.Single(await MessagesAsync(sent.Dialog, _boris)).GetProperty("text").GetString());
        Assert.DoesNotContain(api.Events.Published, e => e.Type == MessageEvents.EditedType);

        // Deleting has no such limit.
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, sent.Path, _anna)).Status);
    }

    [Fact]
    public async Task ADeletedMessageIsGoneForBothAndLeavesNoText()
    {
        var first = await WriteAsync("Первое");
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var secret = await WriteAsync("Тайна", Guid.CreateVersion7());
        await SendAsync(HttpMethod.Patch, secret.Path, _anna, new { text = "Тайна вторая" });
        Assert.Equal(2, await UnreadAsync(_boris));
        api.Events.Clear();

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, secret.Path, _anna)).Status);

        // Both are told which message it was and nothing of what it said.
        Assert.Equal([_anna, _boris], api.Events.Published.Select(e => Account(e.Topic)).Order());
        Assert.All(api.Events.Published, e => Assert.Equal(
            (MessageEvents.DeletedType, (object)new MessageDeletedEvent(secret.Dialog, secret.Id)), (e.Type, e.Data)));
        foreach (var participant in new[] { _anna, _boris })
        {
            Assert.Equal(["Первое"], (await MessagesAsync(secret.Dialog, participant)).Select(m => m.GetProperty("text").GetString()));
            var row = await RowAsync(participant);
            Assert.Equal("Первое", row.GetProperty("lastMessage").GetProperty("text").GetString());
            Assert.Equal(first.Body.GetProperty("sentAt").GetDateTimeOffset(), row.GetProperty("lastMessageAt").GetDateTimeOffset());
        }

        Assert.Equal(1, await UnreadAsync(_boris));

        // No table of the module, its outbox included, has the text any more.
        Assert.Equal(0, await RowsWithAsync("Тайна"));
        Assert.True(await RowsWithAsync("Первое") > 0);

        // There is nothing left to change or to delete.
        foreach (var method in new[] { HttpMethod.Patch, HttpMethod.Delete })
        {
            var gone = await SendAsync(method, secret.Path, _anna, method == HttpMethod.Patch ? new { text = "Вернись" } : null);
            Assert.Equal(HttpStatusCode.NotFound, gone.Status);
            Assert.Equal(MessageActionEndpoints.MessageNotFoundCode, Code(gone.Body));
        }
    }

    [Fact]
    public async Task ARepeatedSendDoesNotBringADeletedMessageBack()
    {
        var key = Guid.CreateVersion7();
        var sent = await WriteAsync("Один раз", key);
        await SendAsync(HttpMethod.Delete, sent.Path, _anna);
        api.Events.Clear();

        foreach (var path in new[] { $"/api/v1/dialogs/with/{_boris}/messages", $"/api/v1/dialogs/{sent.Dialog}/messages" })
        {
            var again = await SendAsync(HttpMethod.Post, path, _anna, new { text = "Один раз", clientId = key });
            Assert.Equal(HttpStatusCode.Gone, again.Status);
            Assert.Equal(DialogEndpoints.DeletedCode, Code(again.Body));
        }

        Assert.Empty(await MessagesAsync(sent.Dialog, _boris));
        Assert.Empty(api.Events.Published);
        // The key is the sender's: the other person may use the same one.
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/{sent.Dialog}/messages", _boris, new { text = "Моё", clientId = key })).Status);
    }

    [Fact]
    public async Task RetriesRacingTheDeletionNeverBringTheMessageBack()
    {
        for (var round = 0; round < 10; round++)
        {
            var key = Guid.CreateVersion7();
            var sent = await WriteAsync("Гонка", key);
            var retries = Enumerable.Range(0, 4).Select(_ => SendAsync(
                HttpMethod.Post, $"/api/v1/dialogs/{sent.Dialog}/messages", _anna, new { text = "Гонка", clientId = key }));
            var deletion = SendAsync(HttpMethod.Delete, sent.Path, _anna);
            foreach (var answer in await Task.WhenAll(retries))
            {
                Assert.Contains(answer.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Gone });
            }

            Assert.Equal(HttpStatusCode.NoContent, (await deletion).Status);
            Assert.Empty(await MessagesAsync(sent.Dialog, _boris));
        }
    }

    [Fact]
    public async Task TwoChangesAtOnceLeaveTheOneWithTheLaterTimeOnEverySide()
    {
        var sent = await WriteAsync("Ноль");
        api.Events.Clear();
        var answers = await Task.WhenAll(Enumerable.Range(1, 6)
            .Select(n => SendAsync(HttpMethod.Patch, sent.Path, _anna, new { text = $"Версия {n}" })));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.Status));

        var kept = Assert.Single(await MessagesAsync(sent.Dialog, _boris)).GetProperty("text").GetString();
        var views = api.Events.Published.Select(e => (MessageView)e.Data!).DistinctBy(v => v.Text).ToArray();
        Assert.Equal(6, views.Select(v => v.EditedAt).Distinct().Count());
        Assert.Equal(kept, views.MaxBy(v => v.EditedAt)!.Text);
    }

    [Fact]
    public async Task APictureStopsOpeningWithItsMessageAndItsCaptionMayGoAlone()
    {
        var image = await UploadAsync();
        var sent = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Подпись", images = new[] { image } });
        var dialog = sent.Body.GetProperty("dialogId").GetGuid();
        var path = $"/api/v1/dialogs/{dialog}/messages/{sent.Body.GetProperty("id").GetGuid()}";
        var picture = $"/api/v1/dialogs/{dialog}/images/{image}";

        var bare = await SendAsync(HttpMethod.Patch, path, _anna, new { text = "" });
        Assert.Equal(HttpStatusCode.OK, bare.Status);
        Assert.Equal(string.Empty, bare.Body.GetProperty("text").GetString());
        var captioned = await SendAsync(HttpMethod.Patch, path, _anna, new { text = "Новая подпись" });
        Assert.Equal(image, Assert.Single(captioned.Body.GetProperty("images").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(picture, _boris));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, path, _anna)).Status);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(picture, _anna));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(picture, _boris));
    }

    [Fact]
    public async Task OnlyTheSenderMayAndAStrangerLearnsNothing()
    {
        var sent = await WriteAsync("Моё");
        var unknown = $"/api/v1/dialogs/{Guid.CreateVersion7()}/messages/{sent.Id}";
        var elsewhere = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_vera}/messages", _anna, new { text = "Вере" });
        var wrongDialog = $"/api/v1/dialogs/{elsewhere.Body.GetProperty("dialogId").GetGuid()}/messages/{sent.Id}";
        api.Events.Clear();
        foreach (var method in new[] { HttpMethod.Patch, HttpMethod.Delete })
        {
            var body = method == HttpMethod.Patch ? new { text = "Чужое" } : null;
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, sent.Path, null, body)).Status);

            var peer = await SendAsync(method, sent.Path, _boris, body);
            Assert.Equal(HttpStatusCode.Forbidden, peer.Status);
            Assert.Equal(MessageActionEndpoints.NotAuthorCode, Code(peer.Body));

            // A stranger's answer for a real message and for one that does not exist is the same.
            foreach (var path in new[] { sent.Path, unknown })
            {
                var stranger = await SendAsync(method, path, _vera, body);
                Assert.Equal(HttpStatusCode.NotFound, stranger.Status);
                Assert.Equal(DialogEndpoints.DialogNotFoundCode, Code(stranger.Body));
            }

            Assert.Equal(MessageActionEndpoints.MessageNotFoundCode, Code((await SendAsync(method, wrongDialog, _anna, body)).Body));
        }

        Assert.Empty(api.Events.Published);
        Assert.Equal("Моё", Assert.Single(await MessagesAsync(sent.Dialog, _boris)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task ABannedOrBlockedSenderStillDeletesButDoesNotChange()
    {
        var sent = await WriteAsync("До бана");
        var other = await WriteAsync("Ещё одно");
        await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{_anna}", _boris);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, other.Path, _anna)).Status);
        await SendAsync(HttpMethod.Delete, $"/api/v1/preferences/me/blocks/{_anna}", _boris);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AccountRoles>()
                .GrantAsync(_vera, Roles.Moderator, RoleChange.ByCommand, Ct);
            var (outcome, _) = await scope.ServiceProvider.GetRequiredService<AccountBans>()
                .PutAsync(_anna, RestrictionKinds.Messages, null, "abuse", null, _vera, Ct);
            Assert.Equal(BanOutcome.Done, outcome);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Patch, sent.Path, _anna, new { text = "После" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, sent.Path, _anna)).Status);
        Assert.Empty(await MessagesAsync(sent.Dialog, _boris));
        // The dialog itself stays, without a last message.
        Assert.Equal(JsonValueKind.Null, (await RowAsync(_boris)).GetProperty("lastMessage").ValueKind);
    }

    [Fact]
    public async Task ACursorHoldsWhenItsMessageIsDeleted()
    {
        var sent = new List<Sent>();
        for (var n = 1; n <= 5; n++)
        {
            sent.Add(await WriteAsync($"{n}"));
            api.Time.Advance(TimeSpan.FromSeconds(1));
        }

        var list = $"/api/v1/dialogs/{sent[0].Dialog}/messages?limit=2";
        var page = await SendAsync(HttpMethod.Get, list, _boris);
        // The cursor stands on «4», the last of the page shown.
        await SendAsync(HttpMethod.Delete, sent[3].Path, _anna);
        var next = await SendAsync(HttpMethod.Get, $"{list}&cursor={page.Body.GetProperty("nextCursor").GetString()}", _boris);
        Assert.Equal(["3", "2"], next.Body.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("text").GetString()));
    }

    private sealed record Sent(Guid Dialog, Guid Id, JsonElement Body)
    {
        public string Path => $"/api/v1/dialogs/{Dialog}/messages/{Id}";
    }

    private async Task<Sent> WriteAsync(string text, Guid? clientId = null)
    {
        var (status, body) = await SendAsync(
            HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text, clientId });
        Assert.Equal(HttpStatusCode.Created, status);
        return new Sent(body.GetProperty("dialogId").GetGuid(), body.GetProperty("id").GetGuid(), body);
    }

    private static string? Code(JsonElement problem) => problem.GetProperty("code").GetString();

    private Guid Account(RealtimeTopic topic) =>
        new[] { _anna, _boris, _vera }.Single(a => RealtimeTopic.Account(a) == topic);

    private async Task<JsonElement[]> MessagesAsync(Guid dialog, Guid reader) =>
        [.. (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialog}/messages", reader)).Body.GetProperty("items").EnumerateArray()];

    private async Task<JsonElement> RowAsync(Guid reader) =>
        Assert.Single((await SendAsync(HttpMethod.Get, "/api/v1/dialogs", reader)).Body.GetProperty("items").EnumerateArray());

    private async Task<int> UnreadAsync(Guid reader) =>
        (await SendAsync(HttpMethod.Get, "/api/v1/dialogs/unread", reader)).Body.GetProperty("unread").GetInt32();

    // How many rows of all the tables of the module's schema have the text anywhere in them.
    private async Task<long> RowsWithAsync(string text)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MessagesDbContext>();
        var tables = await db.Database
            .SqlQuery<string>($"SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'messages'")
            .ToListAsync(Ct);
        Assert.Contains("messages", tables);
        var pattern = $"%{text}%";
        long found = 0;
        foreach (var table in tables)
        {
            var sql = $"SELECT count(*) AS \"Value\" FROM messages.\"{table}\" t WHERE t::text LIKE {{0}}";
            found += await db.Database.SqlQueryRaw<long>(sql, pattern).SingleAsync(Ct);
        }

        return found;
    }

    private async Task<Guid> UploadAsync()
    {
        using var bitmap = new SKBitmap(40, 30);
        bitmap.Erase(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = new ByteArrayContent(png.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var form = new MultipartFormDataContent { { file, "file", "a.png" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media/private") { Content = form };
        request.As(_anna.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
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

    private async Task<HttpStatusCode> StatusAsync(string path, Guid account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.As(account.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        return response.StatusCode;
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
