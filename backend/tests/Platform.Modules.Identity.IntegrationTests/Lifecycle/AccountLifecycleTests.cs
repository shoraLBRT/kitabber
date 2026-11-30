using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.IntegrationTests.Email;
using Platform.Modules.Identity.Lifecycle;

namespace Platform.Modules.Identity.IntegrationTests.Lifecycle;

/// <summary>
/// E03-11 (FR-AUTH, ADR-0180): the owner freezes and unfreezes the account, asks to delete it with the fate of the posts
/// and comments, and can restore it within the waiting period; after it the account is erased and account.deleted
/// carries the choice, so every module erases its data. Hiding and showing the profile are account.frozen and
/// account.unfrozen. A guest is refused, and an unknown fate is a validation error.
/// </summary>
public sealed class AccountLifecycleTests(EmailApi api) : IClassFixture<EmailApi>, IAsyncLifetime
{
    private const string _path = "/api/v1/account/lifecycle";
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private readonly ConcurrentQueue<(string Name, Guid AccountId, object Message)> _events = new();
    private HostReceiveEndpointHandle? _endpoint;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAndListenAsync();
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"identity-tests-lifecycle-{Guid.NewGuid():N}",
            (_, endpoint) =>
            {
                endpoint.Handler<AccountFrozen>(c => Keep(AccountEventNames.Frozen, c.Message.AccountId, c.Message));
                endpoint.Handler<AccountUnfrozen>(c => Keep(AccountEventNames.Unfrozen, c.Message.AccountId, c.Message));
                endpoint.Handler<AccountDeleted>(c => Keep(AccountEventNames.Deleted, c.Message.AccountId, c.Message));
            });
        await _endpoint.Ready;
    }

    public async ValueTask DisposeAsync()
    {
        if (_endpoint is not null)
        {
            await _endpoint.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task TheOwnerFreezesAndUnfreezesTheAccount()
    {
        var account = await ConfirmedAccountAsync();

        var frozen = await OkAsync(HttpMethod.Put, $"{_path}/freeze", account);
        Assert.Equal(api.Time.GetUtcNow(), frozen.GetProperty("frozenAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, frozen.GetProperty("deletionRequestedAt").ValueKind);
        await EventuallyAsync(account, AccountEventNames.Frozen);

        var again = await OkAsync(HttpMethod.Put, $"{_path}/freeze", account);
        Assert.Equal(
            frozen.GetProperty("frozenAt").GetDateTimeOffset(),
            again.GetProperty("frozenAt").GetDateTimeOffset(),
            TimeSpan.FromMilliseconds(1));

        var unfrozen = await OkAsync(HttpMethod.Delete, $"{_path}/freeze", account);
        Assert.Equal(JsonValueKind.Null, unfrozen.GetProperty("frozenAt").ValueKind);
        await EventuallyAsync(account, AccountEventNames.Unfrozen);
        Assert.Single(_events, e => e.AccountId == account && e.Name == AccountEventNames.Frozen);
    }

    [Fact]
    public async Task ADeletedAccountIsRestoredWithinTheWaitingPeriod()
    {
        var account = await ConfirmedAccountAsync();

        var requested = await OkAsync(HttpMethod.Put, $"{_path}/deletion", account, new { content = "delete" });
        Assert.Equal("delete", requested.GetProperty("content").GetString());
        Assert.Equal(
            api.Time.GetUtcNow() + AccountLifecycleRules.ErasureDelay, requested.GetProperty("erasureAt").GetDateTimeOffset());
        await EventuallyAsync(account, AccountEventNames.Frozen);

        api.Time.Advance(AccountLifecycleRules.ErasureDelay - TimeSpan.FromHours(1));
        await EraseDueAsync();
        var restored = await OkAsync(HttpMethod.Delete, $"{_path}/deletion", account);
        Assert.Equal(JsonValueKind.Null, restored.GetProperty("deletionRequestedAt").ValueKind);
        await EventuallyAsync(account, AccountEventNames.Unfrozen);

        api.Time.Advance(TimeSpan.FromDays(60));
        await EraseDueAsync();
        Assert.True(await ExistsAsync(account));
        Assert.DoesNotContain(_events, e => e.AccountId == account && e.Name == AccountEventNames.Deleted);
    }

    [Theory]
    [InlineData("anonymize")]
    [InlineData("delete")]
    public async Task AfterTheWaitingPeriodTheAccountIsErasedWithTheChoice(string content)
    {
        var account = await ConfirmedAccountAsync();
        await OkAsync(HttpMethod.Put, $"{_path}/deletion", account, new { content });

        api.Time.Advance(AccountLifecycleRules.ErasureDelay + TimeSpan.FromMinutes(1));
        await EraseDueAsync();

        Assert.False(await ExistsAsync(account));
        var deleted = (AccountDeleted)(await EventuallyAsync(account, AccountEventNames.Deleted)).Message;
        Assert.Equal(content, deleted.Content);
        using var gone = await api.SendAsync(HttpMethod.Get, _path, account);
        Assert.Equal(HttpStatusCode.Unauthorized, gone.StatusCode);
    }

    [Fact]
    public async Task AGuestIsRefusedAndAnUnknownFateIsInvalid()
    {
        var account = await ConfirmedAccountAsync();

        using var guest = await api.SendAsync(HttpMethod.Put, $"{_path}/freeze", null);
        using var invalid = await api.SendAsync(HttpMethod.Put, $"{_path}/deletion", account, new { content = "sell" });
        var state = await OkAsync(HttpMethod.Get, _path, account);

        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var errors = (await invalid.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("content", out _));
        Assert.Equal(JsonValueKind.Null, state.GetProperty("deletionRequestedAt").ValueKind);
    }

    private async Task<Guid> ConfirmedAccountAsync()
    {
        var account = await api.CreateAccountAsync();
        var code = await api.RequestCodeAsync(account, $"life.{Guid.NewGuid():N}@example.com");
        using var confirmed = await api.ConfirmAsync(account, code);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        return account;
    }

    private async Task EraseDueAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountLifecycle>()
            .EraseDueAsync(scope.ServiceProvider.GetRequiredService<AccountDeletions>(), Ct);
    }

    private async Task<bool> ExistsAsync(Guid account)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts.AnyAsync(a => a.Id == account, Ct);
    }

    private async Task<JsonElement> OkAsync(HttpMethod method, string path, Guid account, object? body = null)
    {
        using var response = await api.SendAsync(method, path, account, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private Task Keep(string name, Guid account, object message)
    {
        _events.Enqueue((name, account, message));
        return Task.CompletedTask;
    }

    private async Task<(string Name, Guid AccountId, object Message)> EventuallyAsync(Guid account, string name)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            if (_events.FirstOrDefault(e => e.AccountId == account && e.Name == name) is { Name: not null } found)
            {
                return found;
            }

            Assert.True(DateTime.UtcNow < deadline, $"no {name} for {account} within {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
