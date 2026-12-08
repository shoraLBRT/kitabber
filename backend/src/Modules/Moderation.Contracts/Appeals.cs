namespace Platform.Modules.Moderation.Contracts;

/// <summary>
/// What an appeal is filed against (E15-21, ADR-0192): a sanction of a post or a ban of an account. The names are those
/// of the API and are never renamed.
/// </summary>
public static class AppealSubjects
{
    /// <summary>
    /// A sanction of a post, one of <see cref="SanctionKinds.Reversible"/>, or of a comment
    /// (<see cref="SanctionKinds.OfComments"/>, ADR-0225).
    /// </summary>
    public const string Sanction = "sanction";

    /// <summary>A ban of an account, one of <see cref="RestrictionKinds"/>.</summary>
    public const string Ban = "ban";

    public static IReadOnlyList<string> All { get; } = [Sanction, Ban];
}

/// <summary>The outcome of an appeal (E15-21, ADR-0192); it is final.</summary>
public static class AppealOutcomes
{
    /// <summary>The decision stays.</summary>
    public const string Upheld = "upheld";

    /// <summary>The decision is overturned: the sanction or the ban is lifted.</summary>
    public const string Overturned = "overturned";

    public static IReadOnlyList<string> All { get; } = [Upheld, Overturned];
}

/// <summary>
/// A moderator other than the one who decided ruled on an appeal (E15-21, ADR-0192): an internal event, published
/// through the outbox of the Moderation module with the decision and its journal line. The author hears the outcome
/// from «Модерация»; neither moderator is in it.
/// </summary>
/// <param name="AppealId">The appeal; one appeal notifies once.</param>
/// <param name="AuthorAccountId">Who appealed, who is notified.</param>
/// <param name="Subject">One of <see cref="AppealSubjects"/>.</param>
/// <param name="Kind">The kind of the sanction or the ban appealed.</param>
/// <param name="PostId">The post of a sanction; <c>null</c> for a ban.</param>
/// <param name="Overturned">Whether the decision was overturned.</param>
/// <param name="Answer">The moderator's words to the author; <c>null</c> without any.</param>
/// <param name="OccurredAt">When the appeal was decided.</param>
/// <param name="CommentId">The comment of a sanction of a comment (ADR-0225); <c>null</c> for the rest.</param>
public sealed record AppealDecided(
    Guid AppealId,
    Guid AuthorAccountId,
    string Subject,
    string Kind,
    Guid? PostId,
    bool Overturned,
    string? Answer,
    DateTimeOffset OccurredAt,
    Guid? CommentId = null);
