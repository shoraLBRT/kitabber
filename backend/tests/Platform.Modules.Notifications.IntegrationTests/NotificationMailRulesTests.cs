using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Notifications.Mails;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>E12-07 (ADR-0213): the schedule of the digest, the words and the links of the rows, the settings.</summary>
public sealed class NotificationMailRulesTests
{
    private static readonly Guid _id = new("01900000-0000-7000-8000-000000000001");

    // Saturday, 10:00 in Moscow is 07:00 UTC; the window is a day.
    [Theory]
    [InlineData("2026-12-12T06:59:59Z", null)]
    [InlineData("2026-12-12T07:00:00Z", "2026-12-12T07:00:00Z")]
    [InlineData("2026-12-13T06:59:59Z", "2026-12-12T07:00:00Z")]
    [InlineData("2026-12-13T07:00:00Z", null)]
    [InlineData("2026-12-11T22:00:00Z", null)]
    [InlineData("2027-01-02T08:00:00Z", "2027-01-02T07:00:00Z")]
    public void TheDigestIsDueOnSaturdayMorning(string now, string? moment) =>
        Assert.Equal(
            moment is null ? null : DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture),
            NotificationMailRules.DigestDue(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture)));

    [Fact]
    public void EveryTypeHasWordsAndALink() =>
        Assert.All(Enum.GetValues<NotificationType>(), type =>
        {
            var row = Row(type);
            Assert.DoesNotContain("  ", NotificationMailText.Line(row), StringComparison.Ordinal);
            Assert.StartsWith("/", NotificationMailText.Path(row), StringComparison.Ordinal);
        });

    [Fact]
    public void AGroupIsOneLine() =>
        Assert.Equal(
            "Аня и ещё 3 прокомментировали ваш пост: «Горы»",
            NotificationMailText.Line(Row(NotificationType.PostComment) with { Actors = 4, PostTitle = "Горы" }));

    [Fact]
    public void APersonWithoutAShownProfileIsNotNamed() =>
        Assert.Equal(
            "Пользователь подписался на ваш блог",
            NotificationMailText.Line(Row(NotificationType.NewSubscriber) with { ActorTitle = null }));

    // E16-14c, ADR-0260: the person is the actor, but the line is not about them; it leads to their own blog.
    [Fact]
    public void AnAchievementIsNamedAndLeadsToTheOwnBlog()
    {
        var row = Row(NotificationType.AchievementAwarded, achievement: "Первая статья");

        Assert.Equal("Новая ачивка «Первая статья» появилась в вашем блоге", NotificationMailText.Line(row));
        Assert.Equal($"/u/{_id}", NotificationMailText.Path(row with { ActorBlogId = _id }));
        Assert.Equal("/notifications", NotificationMailText.Path(row with { ActorBlogId = null }));
    }

    [Fact]
    public void ABanNamesItsTerm() =>
        Assert.Equal(
            "Модерация ограничила ваш аккаунт до 20 декабря 2026 10:30 (UTC): можно только читать",
            NotificationMailText.Line(Row(
                NotificationType.AccountRestricted,
                RestrictionKinds.General,
                new DateTimeOffset(2026, 12, 20, 10, 30, 0, TimeSpan.Zero))));

    [Fact]
    public void WhatIsGoneLeadsToTheFeedOfNotifications()
    {
        var row = Row(NotificationType.PostComment, postId: _id);

        Assert.Equal("/notifications", NotificationMailText.Path(row));
        Assert.Equal($"/u/-/{_id}", NotificationMailText.Path(row with { PostShown = true }));
    }

    [Fact]
    public void ATitleIsOneShortLine()
    {
        Assert.Equal("а б", NotificationMailText.OneLine(" а\r\n\tб "));
        Assert.Equal(NotificationMailText.TitleMaxLength, NotificationMailText.OneLine(new string('я', 500))!.Length);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("https://example.org", "https://example.org")]
    [InlineData("http://localhost:3000/", "http://localhost:3000")]
    public void TheAddressOfTheSiteIsTheSwitch(string? value, string? site)
    {
        var settings = NotificationMailSettings.Read(Config(value));

        Assert.Equal(site, settings.SiteUrl);
        Assert.Equal(site is not null, settings.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(1), settings.Interval);
    }

    [Theory]
    [InlineData("example.org")]
    [InlineData("ftp://example.org")]
    [InlineData("https://example.org/path")]
    public void AWrongAddressStopsTheHost(string value) =>
        Assert.Contains(
            NotificationMailSettings.SiteUrlKey,
            Assert.Throws<InvalidOperationException>(() => NotificationMailSettings.Read(Config(value))).Message,
            StringComparison.Ordinal);

    private static MailRowSource Row(
        NotificationType type, string? sanction = null, DateTimeOffset? until = null, Guid? postId = null,
        string? achievement = null) =>
        new(
            new Notification
            {
                Id = _id,
                Type = type,
                Sanction = sanction,
                Until = until,
                PostId = postId,
                Achievement = achievement,
            },
            1, "Аня", null, null, false, null);

    private static IConfiguration Config(string? site) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [NotificationMailSettings.SiteUrlKey] = site })
            .Build();
}
