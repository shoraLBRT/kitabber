namespace Platform.Modules.Blogs.Contracts;

/// <summary>What a blog or a topic is called (E12-07, ADR-0213).</summary>
/// <param name="Id">The blog.</param>
/// <param name="Kind">A personal blog or a topic.</param>
/// <param name="OwnerAccountId">Its owner; <c>null</c> for a topic without one.</param>
/// <param name="Title">The name, else the nickname with <c>@</c>; <c>null</c> when it has neither.</param>
public sealed record BlogName(Guid Id, BlogKind Kind, Guid? OwnerAccountId, string? Title);

/// <summary>
/// The names of blogs, topics and people for the workers host, such as the notification mails (E12-07, ADR-0213):
/// answered over the schema <c>blogs</c> alone, with no pictures.
/// </summary>
public interface IBlogNames
{
    /// <summary>
    /// The blogs and topics <paramref name="blogIds"/> and the personal blogs of <paramref name="ownerAccountIds"/>, read
    /// at once. A frozen or erased profile and a topic the administration hid are left out, like a blog that does not exist.
    /// </summary>
    Task<IReadOnlyList<BlogName>> FindAsync(
        IReadOnlyCollection<Guid> blogIds, IReadOnlyCollection<Guid> ownerAccountIds, CancellationToken cancellationToken);
}
