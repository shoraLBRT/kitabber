namespace Platform.Modules.Posts.Contracts;

/// <summary>A post of the weekly digest (E12-07, ADR-0213).</summary>
/// <param name="Id">The post.</param>
/// <param name="Title">Its title; a post without one is never in a digest.</param>
/// <param name="BlogId">The blog (a personal blog or a topic) it is in.</param>
/// <param name="AuthorAccountId">Its author.</param>
public sealed record DigestPost(Guid Id, string Title, Guid BlogId, Guid AuthorAccountId);

/// <summary>
/// Chooses the posts of a reader's weekly digest (E12-07, ADR-0213), for the workers host: the Posts module answers over
/// its own tables and leaves out what the feeds leave out for the reader.
/// </summary>
public interface IPostDigest
{
    /// <summary>
    /// The posts published from <paramref name="since"/> to <paramref name="until"/> that <paramref name="readerAccountId"/>
    /// did not open and did not write, at most <paramref name="limit"/>: those of their subscriptions first, then the
    /// rest, each by rating.
    /// </summary>
    Task<IReadOnlyList<DigestPost>> ChooseAsync(
        Guid readerAccountId, DateTimeOffset since, DateTimeOffset until, int limit, CancellationToken cancellationToken);
}
