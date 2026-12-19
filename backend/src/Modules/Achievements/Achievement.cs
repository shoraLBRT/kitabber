namespace Platform.Modules.Achievements;

/// <summary>What an achievement counts (ADR-0260): one kind of a person's contribution, each counted once per subject.</summary>
public enum AchievementMetric
{
    /// <summary>The posts the person published; a post counts once, however often it is published again.</summary>
    PostsPublished = 1,

    /// <summary>The comments the person wrote.</summary>
    CommentsWritten = 2,

    /// <summary>The people who subscribed to the person's personal blog; a person counts once, even after unsubscribing.</summary>
    SubscribersGained = 3,
}

/// <summary>
/// The rule of one achievement (E16-14, ADR-0260): a row of data, not code. A person earns it once the count of
/// <see cref="Metric"/> reaches <see cref="Threshold"/>. A retired rule (<see cref="Enabled"/> off) is not given any
/// more, but those who earned it keep it. Nothing here is bought, gifted or paid for (no monetization).
/// </summary>
public sealed class Achievement
{
    public const int KeyMaxLength = 64;
    public const int TitleMaxLength = 100;
    public const int DescriptionMaxLength = 300;

    /// <summary>The stable name of the rule, such as <c>first-post</c>; the earned marks refer to it.</summary>
    public required string Key { get; init; }

    /// <summary>The name a reader sees.</summary>
    public required string Title { get; set; }

    /// <summary>What it was given for, in a sentence.</summary>
    public required string Description { get; set; }

    public AchievementMetric Metric { get; set; }

    /// <summary>The count of <see cref="Metric"/> that earns it; at least one.</summary>
    public int Threshold { get; set; }

    /// <summary>The place in the profile's showcase: the lower comes first.</summary>
    public int Position { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The starter set (ADR-0260, proposed): the migration writes these rows; the administration may change the rows
    /// later without a release.
    /// </summary>
    public static IReadOnlyList<Achievement> Defaults { get; } =
    [
        new() { Key = "first-post", Title = "Первая статья", Description = "Опубликовал первый пост.", Metric = AchievementMetric.PostsPublished, Threshold = 1, Position = 10 },
        new() { Key = "posts-10", Title = "Серия публикаций", Description = "Опубликовал 10 постов.", Metric = AchievementMetric.PostsPublished, Threshold = 10, Position = 20 },
        new() { Key = "posts-50", Title = "Постоянный автор", Description = "Опубликовал 50 постов.", Metric = AchievementMetric.PostsPublished, Threshold = 50, Position = 30 },
        new() { Key = "first-comment", Title = "Первый комментарий", Description = "Написал первый комментарий.", Metric = AchievementMetric.CommentsWritten, Threshold = 1, Position = 40 },
        new() { Key = "comments-100", Title = "Собеседник", Description = "Написал 100 комментариев.", Metric = AchievementMetric.CommentsWritten, Threshold = 100, Position = 50 },
        new() { Key = "first-subscriber", Title = "Первый читатель", Description = "На блог подписался первый читатель.", Metric = AchievementMetric.SubscribersGained, Threshold = 1, Position = 60 },
        new() { Key = "subscribers-100", Title = "Сто читателей", Description = "На блог подписались 100 читателей.", Metric = AchievementMetric.SubscribersGained, Threshold = 100, Position = 70 },
    ];
}

/// <summary>
/// One counted contribution (ADR-0260): this account did <see cref="Metric"/> with this subject — a post, a comment, a
/// subscriber. The key holds each subject once, so a repeated or replayed event counts nothing.
/// </summary>
public sealed class Contribution
{
    public Guid AccountId { get; init; }

    public AchievementMetric Metric { get; init; }

    /// <summary>The post, the comment or the subscriber's account.</summary>
    public Guid SubjectId { get; init; }

    public DateTimeOffset OccurredAt { get; init; }
}

/// <summary>An achievement an account earned (ADR-0260); the key gives each one once.</summary>
public sealed class AccountAchievement
{
    public Guid AccountId { get; init; }

    public required string AchievementKey { get; init; }

    public DateTimeOffset AwardedAt { get; init; }
}
