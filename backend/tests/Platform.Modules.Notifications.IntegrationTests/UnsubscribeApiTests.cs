using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Settings;
using Platform.Testing.Api;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-08 (FR-NOTIFY, ADR-0214): the link of a letter unsubscribes without a sign-in through
/// <c>/api/v1/notifications/unsubscribe</c> — only the mail of its list, reading it changes nothing, a repeat does nothing,
/// the undo brings back exactly what was on; a token nobody signed and an erased account leave no trace.
/// </summary>
public sealed class UnsubscribeApiTests(PushApi api) : IClassFixture<PushApi>, IAsyncLifetime
{
    private const string _link = "/api/v1/notifications/unsubscribe";
    private Guid _anna;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private UnsubscribeTokens Tokens => api.Services.GetRequiredService<UnsubscribeTokens>();

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        var account = Account.Create(api.Time);
        await api.SaveAsync<IdentityDbContext>(account);
        _anna = account.Id;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task TheLinkOfANotificationMailTurnsOffEveryNotificationMailAndNothingElse()
    {
        await ChooseAsync(_anna, NotificationEvent.Digest, NotificationChannel.Mail, true);
        await ChooseAsync(_anna, NotificationEvent.Reactions, NotificationChannel.Mail, true);
        var other = Guid.CreateVersion7();

        var answer = await PostAsync("", Tokens.Sign(_anna, MailList.Notifications));

        Assert.Equal("notifications", answer.GetProperty("list").GetString());
        var choices = await ChoicesAsync(_anna, other);
        Assert.All(MailLists.EventsOf(MailList.Notifications), e =>
        {
            Assert.False(choices.IsOn(_anna, e, NotificationChannel.Mail));
            Assert.Equal(
                NotificationSettingsRules.Default(e, NotificationChannel.Site), choices.IsOn(_anna, e, NotificationChannel.Site));
            Assert.Equal(
                NotificationSettingsRules.Default(e, NotificationChannel.Push), choices.IsOn(_anna, e, NotificationChannel.Push));
        });
        Assert.True(choices.IsOn(_anna, NotificationEvent.Digest, NotificationChannel.Mail));
        Assert.True(choices.IsOn(other, NotificationEvent.Mentions, NotificationChannel.Mail));
    }

    [Fact]
    public async Task TheLinkOfADigestTurnsOffTheDigestAlone()
    {
        await ChooseAsync(_anna, NotificationEvent.Digest, NotificationChannel.Mail, true);

        var answer = await PostAsync("", Tokens.Sign(_anna, MailList.Digest));

        Assert.Equal("digest", answer.GetProperty("list").GetString());
        var choices = await ChoicesAsync(_anna);
        Assert.False(choices.IsOn(_anna, NotificationEvent.Digest, NotificationChannel.Mail));
        Assert.True(choices.IsOn(_anna, NotificationEvent.Mentions, NotificationChannel.Mail));
    }

    [Fact]
    public async Task ReadingTheLinkChangesNothing()
    {
        var token = Tokens.Sign(_anna, MailList.Notifications);

        Assert.True((await PostAsync("/check", token)).GetProperty("subscribed").GetBoolean());
        Assert.Empty(await RowsAsync());

        await PostAsync("", token);
        Assert.False((await PostAsync("/check", token)).GetProperty("subscribed").GetBoolean());
    }

    [Fact]
    public async Task TheUndoBringsBackWhatWasOnAndOnlyThat()
    {
        await ChooseAsync(_anna, NotificationEvent.Mentions, NotificationChannel.Mail, false);
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var token = Tokens.Sign(_anna, MailList.Notifications);
        var undo = (await PostAsync("", token)).GetProperty("undo").GetString();
        // A repeat turns nothing off, so it has nothing to undo.
        Assert.Equal(JsonValueKind.Null, (await PostAsync("", token)).GetProperty("undo").ValueKind);
        // Touched in the settings since: it stays as the person left it.
        api.Time.Advance(TimeSpan.FromMinutes(1));
        await ChooseAsync(_anna, NotificationEvent.Topics, NotificationChannel.Mail, false);

        Assert.True((await PostAsync("/undo", undo)).GetProperty("subscribed").GetBoolean());

        var choices = await ChoicesAsync(_anna);
        Assert.Equal(
            [NotificationEvent.CommentReplies, NotificationEvent.PostReplies, NotificationEvent.CoAuthors,
                NotificationEvent.Moderation],
            NotificationSettingsRules.Events.Where(e => choices.IsOn(_anna, e, NotificationChannel.Mail)));
    }

    [Fact]
    public async Task TheUndoExpires()
    {
        var undo = (await PostAsync("", Tokens.Sign(_anna, MailList.Notifications))).GetProperty("undo").GetString();
        api.Time.Advance(UnsubscribeTokens.UndoLifetime + TimeSpan.FromSeconds(1));

        await RefusedAsync("/undo", undo);

        Assert.All(await RowsAsync(), row => Assert.False(row.Enabled));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    public async Task ATokenNobodySignedIsRefused(string? token)
    {
        await RefusedAsync("", token);
        await RefusedAsync("/check", token);
        await RefusedAsync("/undo", token);
        // The token of a letter only unsubscribes.
        await RefusedAsync("/undo", Tokens.Sign(_anna, MailList.Digest));
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task AnErasedAccountLeavesNoRows()
    {
        var answer = await PostAsync("", Tokens.Sign(Guid.CreateVersion7(), MailList.Notifications));

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("undo").ValueKind);
        Assert.Empty(await RowsAsync());
    }

    private async Task<JsonElement> PostAsync(string path, string? token)
    {
        using var client = api.CreateClient();
        using var response = await client.PostAsJsonAsync(_link + path, new { token }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task RefusedAsync(string path, string? token)
    {
        using var client = api.CreateClient();
        using var response = await client.PostAsJsonAsync(_link + path, new { token }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(
            UnsubscribeEndpoints.InvalidLinkCode,
            (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
    }

    private async Task ChooseAsync(Guid account, NotificationEvent row, NotificationChannel channel, bool enabled)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/notifications/me/settings");
        request.As(account.ToString("D"));
        request.Content = JsonContent.Create(new
        {
            @event = NotificationSettingsRules.NameOf(row),
            channel = NotificationSettingsRules.NameOf(channel),
            enabled,
        });
        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<NotificationChoices> ChoicesAsync(params Guid[] accounts)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await NotificationChoices.ReadAsync(
            scope.ServiceProvider.GetRequiredService<NotificationsDbContext>(), accounts, Ct);
    }

    private async Task<List<NotificationChoice>> RowsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Choices.AsNoTracking().ToListAsync(Ct);
    }
}
