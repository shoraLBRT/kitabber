namespace Platform.Modules.Posts;

/// <summary>
/// An invitation to be the co-author of a post that waits for an answer (E07-13, ADR-0232). A post has at most one; the
/// row goes when it is accepted, declined or withdrawn. Only the author and the invited person ever see it.
/// </summary>
public sealed class CoAuthorInvitation
{
    /// <summary>The post; the key, so a post has one invitation at a time.</summary>
    public Guid PostId { get; init; }

    /// <summary>The person invited.</summary>
    public Guid AccountId { get; init; }

    public DateTimeOffset InvitedAt { get; init; }
}
