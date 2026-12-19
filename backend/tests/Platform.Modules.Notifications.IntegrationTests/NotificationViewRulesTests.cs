namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>E12-02 (ADR-0093): the names of the types in the API and what a mark-read request may name.</summary>
public sealed class NotificationViewRulesTests
{
    [Fact]
    public void EveryTypeHasItsOwnName()
    {
        var names = Enum.GetValues<NotificationType>().Select(NotificationEndpoints.TypeName).ToList();

        Assert.Equal(
            ["comment_reply", "post_comment", "reaction", "mention", "new_subscriber", "repost", "subscription_post",
                "topic_transfer_offer", "post_mention", "post_reply", "moderation_sanction", "moderation_sanction_lifted",
                "account_restricted", "account_restriction_lifted", "topic_merged", "topic_owner_assigned",
                "topic_owner_removed", "comment_thread_deleted", "moderation_content_rejected",
                "moderation_appeal_upheld", "moderation_appeal_overturned", "co_author_invitation",
                "telegram_post_proposal", "telegram_post_edit", "achievement_awarded"],
            names);
    }

    [Fact]
    public void MarkingNamesOneToAPageOfNotifications()
    {
        Assert.NotNull(NotificationEndpoints.MarkProblem(null));
        Assert.NotNull(NotificationEndpoints.MarkProblem([]));
        Assert.Null(NotificationEndpoints.MarkProblem([Guid.NewGuid()]));
        Assert.Null(NotificationEndpoints.MarkProblem([.. Enumerable.Range(0, NotificationEndpoints.MaxMarked)
            .Select(_ => Guid.NewGuid())]));
        Assert.NotNull(NotificationEndpoints.MarkProblem([.. Enumerable.Range(0, NotificationEndpoints.MaxMarked + 1)
            .Select(_ => Guid.NewGuid())]));
    }
}
