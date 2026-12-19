using Platform.Http.Pagination;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Comments;

/// <summary>A page of a list of comments with the authors of what it shows (#724, ADR-0054).</summary>
/// <param name="Items">The entries of the page.</param>
/// <param name="NextCursor">As in <see cref="CursorPage{T}"/>: <c>null</c> on the last page.</param>
/// <param name="Authors">
/// The personal blogs of the authors of the native comments shown, each once. An author whose blog is missing, frozen
/// or erased is not here, and the comment is signed «Автор».
/// </param>
public sealed record CommentPage<T>(
    IReadOnlyList<T> Items, string? NextCursor, IReadOnlyList<CommentAuthorView> Authors);

/// <summary>The authors an answer with comments carries (#367, #724, ADR-0054), read with one call for the answer.</summary>
internal static class CommentAuthors
{
    /// <summary>
    /// The personal blogs of <paramref name="accounts"/>, each once; a <c>null</c> (a guest comment, a stub) names no one.
    /// </summary>
    public static async Task<IReadOnlyList<CommentAuthorView>> ViewsAsync(
        IBlogDirectory blogs, IEnumerable<Guid?> accounts, CancellationToken ct)
    {
        var ids = accounts.OfType<Guid>().ToHashSet();
        if (ids.Count == 0)
        {
            return [];
        }

        var cards = await blogs.AuthorCardsAsync(ids, ct);
        return
        [
            .. cards.Where(c => c.OwnerAccountId is not null).Select(c => new CommentAuthorView(
                c.OwnerAccountId!.Value, c.Id, c.Name, c.Nickname, c.AvatarSources, c.Verified)),
        ];
    }
}
