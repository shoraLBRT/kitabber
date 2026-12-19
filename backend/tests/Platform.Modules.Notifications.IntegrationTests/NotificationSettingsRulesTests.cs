using Platform.Modules.Notifications.Settings;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-05 (FR-NOTIFY, ADR-0212): the rules of the matrix «событие × канал» — every type has a row, the defaults, what
/// cannot be turned off, the checks of a choice.
/// </summary>
public sealed class NotificationSettingsRulesTests
{
    private static readonly Guid _account = Guid.NewGuid();

    [Fact]
    public void EveryTypeHasARowAndEveryRowHasATypeAndAName()
    {
        var rows = Enum.GetValues<NotificationType>().Select(NotificationSettingsRules.EventOf).Distinct().Order();

        // The digest is a row of its own without a notification (E12-07, ADR-0213).
        Assert.Equal(NotificationSettingsRules.Events.Order(), rows.Append(NotificationEvent.Digest).Order());
        Assert.All(NotificationSettingsRules.Events, row =>
            Assert.Equal(row, NotificationSettingsRules.ParseEvent(NotificationSettingsRules.NameOf(row))));
        Assert.All(Enum.GetValues<NotificationChannel>(), channel =>
            Assert.Equal(channel, NotificationSettingsRules.ParseChannel(NotificationSettingsRules.NameOf(channel))));
    }

    [Theory]
    [InlineData(NotificationEvent.CommentReplies, true, true)]
    [InlineData(NotificationEvent.PostComments, true, false)]
    [InlineData(NotificationEvent.PostReplies, true, true)]
    [InlineData(NotificationEvent.Mentions, true, true)]
    [InlineData(NotificationEvent.SubscriptionPosts, true, false)]
    [InlineData(NotificationEvent.Reactions, false, false)]
    [InlineData(NotificationEvent.Reposts, false, false)]
    [InlineData(NotificationEvent.Subscribers, false, false)]
    [InlineData(NotificationEvent.Topics, true, true)]
    [InlineData(NotificationEvent.Moderation, true, true)]
    [InlineData(NotificationEvent.CoAuthors, true, true)]
    [InlineData(NotificationEvent.Telegram, true, false)]
    [InlineData(NotificationEvent.Achievements, false, false)]
    public void UntouchedAccountHasTheDefaults(NotificationEvent row, bool push, bool mail)
    {
        var untouched = new NotificationChoices([]);

        Assert.True(untouched.IsOn(_account, row, NotificationChannel.Site));
        Assert.Equal(push, untouched.IsOn(_account, row, NotificationChannel.Push));
        Assert.Equal(mail, untouched.IsOn(_account, row, NotificationChannel.Mail));
    }

    // Nobody gets a selection they did not ask for (ADR-0213).
    [Fact]
    public void TheDigestComesOnlyByMailAndOnlyWhenAskedFor()
    {
        var untouched = new NotificationChoices([]);

        Assert.All(Enum.GetValues<NotificationChannel>(), channel =>
            Assert.False(untouched.IsOn(_account, NotificationEvent.Digest, channel)));
        Assert.Empty(NotificationSettingsEndpoints.Problems(new("digest", "mail", true)));
        Assert.Equal(["channel"], NotificationSettingsEndpoints.Problems(new("digest", "site", true)).Keys);
        Assert.Equal(["channel"], NotificationSettingsEndpoints.Problems(new("digest", "push", false)).Keys);
    }

    // A row added later is one nobody has touched: the choices made before it change nothing for it.
    [Fact]
    public void AChoiceChangesItsOwnCheckboxOnly()
    {
        var choices = new NotificationChoices([Choice(NotificationEvent.Mentions, NotificationChannel.Push, false)]);

        Assert.False(choices.IsOn(_account, NotificationType.Mention, NotificationChannel.Push));
        Assert.False(choices.IsOn(_account, NotificationType.PostMention, NotificationChannel.Push));
        Assert.True(choices.IsOn(_account, NotificationType.Mention, NotificationChannel.Site));
        Assert.True(choices.IsOn(_account, NotificationType.Mention, NotificationChannel.Mail));
        Assert.True(choices.IsOn(_account, NotificationType.CommentReply, NotificationChannel.Push));
        Assert.True(choices.IsOn(Guid.NewGuid(), NotificationType.Mention, NotificationChannel.Push));
    }

    [Theory]
    [InlineData(NotificationEvent.Moderation)]
    [InlineData(NotificationEvent.Topics)]
    public void DecisionsAboutThePersonAlwaysComeToTheSite(NotificationEvent row)
    {
        var choices = new NotificationChoices(
            [Choice(row, NotificationChannel.Site, false), Choice(row, NotificationChannel.Push, false)]);

        Assert.True(choices.IsOn(_account, row, NotificationChannel.Site));
        Assert.False(choices.IsOn(_account, row, NotificationChannel.Push));
        var name = NotificationSettingsRules.NameOf(row);
        Assert.Equal(["enabled"], NotificationSettingsEndpoints.Problems(new(name, "site", false)).Keys);
        Assert.Empty(NotificationSettingsEndpoints.Problems(new(name, "site", true)));
        Assert.Empty(NotificationSettingsEndpoints.Problems(new(name, "push", false)));
    }

    [Theory]
    [InlineData("gifts", "site", true, "event")]
    [InlineData("Reactions", "site", true, "event")]
    [InlineData(null, "site", true, "event")]
    [InlineData("reactions", "sms", true, "channel")]
    [InlineData("reactions", null, true, "channel")]
    [InlineData("reactions", "site", null, "enabled")]
    public void AnInvalidChoiceNamesItsField(string? row, string? channel, bool? enabled, string field) =>
        Assert.Equal([field], NotificationSettingsEndpoints.Problems(new(row, channel, enabled)).Keys);

    private static NotificationChoice Choice(NotificationEvent row, NotificationChannel channel, bool enabled) =>
        new() { AccountId = _account, Event = row, Channel = channel, Enabled = enabled };
}
