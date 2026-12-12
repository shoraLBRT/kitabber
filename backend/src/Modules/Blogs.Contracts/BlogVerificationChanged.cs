namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// An administrator put or took the mark of authenticity of a personal blog (E16-09, ADR-0259): an internal event of the
/// platform, published through the outbox of the Blogs module in the same transaction as the change. The Moderation module
/// writes it into the moderators' journal.
/// </summary>
/// <param name="BlogId">The personal blog.</param>
/// <param name="OwnerAccountId">The blog's owner.</param>
/// <param name="Verified"><c>true</c> when the mark was put, <c>false</c> when it was taken.</param>
/// <param name="ActorAccountId">The administrator.</param>
/// <param name="Note">What the administrator wrote about the grounds; <c>null</c> when nothing.</param>
/// <param name="OccurredAt">When it happened.</param>
public sealed record BlogVerificationChanged(
    Guid BlogId,
    Guid OwnerAccountId,
    bool Verified,
    Guid ActorAccountId,
    string? Note,
    DateTimeOffset OccurredAt)
{
    /// <summary>The kind of its line in the moderators' journal; never renamed.</summary>
    public const string JournalKind = "blog_verification";
}
