using System.Buffers.Text;
using Microsoft.Extensions.Configuration;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Settings;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-08 (ADR-0214): the token of an unsubscribe link — bound to the account and the list, refused once changed, good after
/// a rotation of the key while the previous one is kept, and never mistaken for the token that undoes.
/// </summary>
public sealed class UnsubscribeTokensTests
{
    private const string _old = "old-key-old-key-old-key-old-key-old";
    private const string _new = "new-key-new-key-new-key-new-key-new";
    private static readonly DateTimeOffset _at = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private readonly Guid _account = Guid.CreateVersion7();

    [Theory]
    [InlineData(MailList.Notifications)]
    [InlineData(MailList.Digest)]
    public void ATokenNamesItsAccountAndItsList(MailList list)
    {
        var token = Tokens(_new).Sign(_account, list);

        Assert.Equal((_account, list), Tokens(_new).Read(token));
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
    }

    [Fact]
    public void AChangedTokenIsRefused()
    {
        var tokens = Tokens(_new);
        var bytes = Base64Url.DecodeFromChars(tokens.Sign(_account, MailList.Digest));
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] ^= 1;
            Assert.Null(tokens.Read(Base64Url.EncodeToString(bytes)));
            bytes[i] ^= 1;
        }

        Assert.NotNull(tokens.Read(Base64Url.EncodeToString(bytes)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("token")]
    [InlineData("!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!")]
    public void AForeignStringIsRefused(string? token)
    {
        Assert.Null(Tokens(_new).Read(token));
        Assert.Null(Tokens(_new).ReadUndo(token, _at));
    }

    [Fact]
    public void ThePreviousKeyKeepsTheLettersSentWorking()
    {
        var sent = Tokens(_old).Sign(_account, MailList.Notifications);

        Assert.Null(Tokens(_new).Read(sent));
        Assert.Equal((_account, MailList.Notifications), Tokens(_new, _old).Read(sent));
        Assert.Equal(Tokens(_new).Sign(_account, MailList.Digest), Tokens(_new, _old).Sign(_account, MailList.Digest));
    }

    [Fact]
    public void TheUndoTokenIsAnotherKindAndExpires()
    {
        var tokens = Tokens(_new);
        var undo = tokens.SignUndo(_account, MailList.Digest, _at);

        Assert.Null(tokens.Read(undo));
        Assert.Null(tokens.ReadUndo(tokens.Sign(_account, MailList.Digest), _at));
        Assert.Equal((_account, MailList.Digest, _at), tokens.ReadUndo(undo, _at + UnsubscribeTokens.UndoLifetime));
        Assert.Null(tokens.ReadUndo(undo, _at + UnsubscribeTokens.UndoLifetime + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void WithoutAKeyNothingIsValidAndAShortOneStopsTheHost()
    {
        Assert.Null(Tokens(null).Read(Tokens(_new).Sign(_account, MailList.Digest)));
        Assert.Throws<InvalidOperationException>(() => Tokens(null).Sign(_account, MailList.Digest));
        var problem = Assert.Throws<InvalidOperationException>(() => Tokens("short-secret")).Message;
        Assert.Contains(UnsubscribeTokens.KeyKey, problem, StringComparison.Ordinal);
        Assert.DoesNotContain("short-secret", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TheKeyIsRequiredOnceTheMailsAreOn()
    {
        var key = UnsubscribeTokens.Settings.Single(s => s.Key == UnsubscribeTokens.KeyKey);

        Assert.True(key.Secret);
        Assert.False(key.RequiredWhen!(Config([])));
        Assert.True(key.RequiredWhen!(Config(new() { [NotificationMailSettings.SiteUrlKey] = "https://example.org" })));
        Assert.Subset(
            NotificationMailSettings.Workers.Select(s => s.Key).ToHashSet(),
            NotificationMailSettings.Api.Select(s => s.Key).ToHashSet());
    }

    [Fact]
    public void EveryMailOfTheSettingsIsInOneList() =>
        Assert.Equal(
            NotificationSettingsRules.Events.Where(e => NotificationSettingsRules.Has(e, NotificationChannel.Mail)).Order(),
            Enum.GetValues<MailList>().SelectMany(MailLists.EventsOf).Order());

    private static UnsubscribeTokens Tokens(string? key, string? previous = null) =>
        UnsubscribeTokens.Read(Config(new()
        {
            [UnsubscribeTokens.KeyKey] = key,
            [UnsubscribeTokens.PreviousKeyKey] = previous,
        }));

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
