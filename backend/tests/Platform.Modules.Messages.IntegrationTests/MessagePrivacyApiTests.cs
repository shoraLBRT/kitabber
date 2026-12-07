using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity;
using Platform.Modules.Preferences.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Messages.IntegrationTests;

/// <summary>E13-08 (ADR-0204): the rule of who may write, without a database.</summary>
public sealed class MessageGateRulesTests
{
    [Fact]
    public void TheBlackListComesBeforeTheSetting()
    {
        Assert.Equal(MessageRefusal.Blocked, MessageGate.Decide(true, IncomingMessages.Everyone, true));
        Assert.Equal(MessageRefusal.Blocked, MessageGate.Decide(true, IncomingMessages.Nobody, false));
    }

    [Fact]
    public void EveryoneLetsAllInNobodyNoOneAndSubscriptionsOnlyThePeopleTheRecipientFollows()
    {
        Assert.Null(MessageGate.Decide(false, IncomingMessages.Everyone, false));
        Assert.Equal(MessageRefusal.Closed, MessageGate.Decide(false, IncomingMessages.Nobody, true));
        Assert.Equal(MessageRefusal.SubscriptionsOnly, MessageGate.Decide(false, IncomingMessages.Subscriptions, false));
        Assert.Null(MessageGate.Decide(false, IncomingMessages.Subscriptions, true));
    }
}

/// <summary>
/// E13-08 (ADR-0204) on a real database: a person the recipient blocked cannot write to them, neither a first message
/// nor into a dialog made earlier, and the server holds to the recipient's «Кто может писать мне» — everyone, the
/// people they follow, or no one. Reading the dialog stays.
/// </summary>
public sealed class MessagePrivacyApiTests(MessagesApi api) : IClassFixture<MessagesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _anna;
    private Guid _boris;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _anna = await SaveAccountAsync(1, "dmp-anna@example.com");
        _boris = await SaveAccountAsync(2, "dmp-boris@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ABlockedPersonCannotWriteNorIntoAnEarlierDialogUntilUnblocked()
    {
        var first = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Привет" });
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var dialog = first.Body.GetProperty("dialogId").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{_boris}", _anna)).Status);

        var toAccount = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Ещё" });
        Assert.Equal(HttpStatusCode.Forbidden, toAccount.Status);
        Assert.Equal(MessageGate.RecipientBlockedCode, toAccount.Body.GetProperty("code").GetString());
        var toDialog = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", _boris, new { text = "Ещё" });
        Assert.Equal(HttpStatusCode.Forbidden, toDialog.Status);
        Assert.Equal(MessageGate.RecipientBlockedCode, toDialog.Body.GetProperty("code").GetString());

        // The dialog stays readable, and the one who blocked may still write.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/dialogs/{dialog}/messages", _boris)).Status);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", _anna, new { text = "Пока" })).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/v1/preferences/me/blocks/{_boris}", _anna)).Status);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/{dialog}/messages", _boris, new { text = "Снова" })).Status);
    }

    [Fact]
    public async Task TheServerHoldsToWhoMayWrite()
    {
        var defaults = await SendAsync(HttpMethod.Get, "/api/v1/preferences/me", _anna);
        Assert.Equal("everyone", defaults.Body.GetProperty("messages").GetProperty("incoming").GetString());
        var key = Guid.CreateVersion7();
        var sent = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Привет", clientId = key });
        Assert.Equal(HttpStatusCode.Created, sent.Status);

        var closed = await SendAsync(HttpMethod.Put, "/api/v1/preferences/me/messages", _anna, new { incoming = "nobody" });
        Assert.Equal(HttpStatusCode.OK, closed.Status);
        Assert.Equal("nobody", closed.Body.GetProperty("messages").GetProperty("incoming").GetString());
        var refused = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Ещё" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(MessageGate.RecipientClosedCode, refused.Body.GetProperty("code").GetString());
        // A retry of a message that already went in is still that message.
        var retried = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Привет", clientId = key });
        Assert.Equal(HttpStatusCode.OK, retried.Status);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, "/api/v1/preferences/me/messages", _anna, new { incoming = "subscriptions" })).Status);
        var notFollowed = await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Ещё" });
        Assert.Equal(HttpStatusCode.Forbidden, notFollowed.Status);
        Assert.Equal(MessageGate.RecipientSubscriptionsOnlyCode, notFollowed.Body.GetProperty("code").GetString());

        // Anna follows Boris: his personal blog is among her subscriptions.
        Guid borisBlog;
        await using (var scope = api.Services.CreateAsyncScope())
        {
            borisBlog = (await scope.ServiceProvider.GetRequiredService<IBlogDirectory>().EnsurePersonalBlogAsync(_boris, Ct)).Id;
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/v1/blogs/{borisBlog}/subscription", _anna)).Status);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_anna}/messages", _boris, new { text = "Ещё" })).Status);

        // The setting is the recipient's: Boris did not narrow his, so Anna writes to him freely.
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, $"/api/v1/dialogs/with/{_boris}/messages", _anna, new { text = "Ответ" })).Status);

        var wrong = await SendAsync(HttpMethod.Put, "/api/v1/preferences/me/messages", _anna, new { incoming = "friends" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Put, "/api/v1/preferences/me/messages", null, new { incoming = "nobody" })).Status);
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
