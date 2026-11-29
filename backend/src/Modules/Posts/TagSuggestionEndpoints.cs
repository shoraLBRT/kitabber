using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;

namespace Platform.Modules.Posts;

/// <summary>A tag the editor's suggestion offers (E05-21, ADR-0148).</summary>
/// <param name="Name">The tag as it is stored: lower-case, without <c>#</c>.</param>
/// <param name="Posts">How many published posts carry it.</param>
public sealed record TagSuggestionView(string Name, int Posts);

/// <summary>
/// <c>/api/v1/tags/suggestions</c> (E05-21, ADR-0148): the tags of published posts that begin with what the author
/// typed after <c>#</c>, the most used first, for the editor's suggestion. The prefix is asked for in any case, with or
/// without its <c>#</c>; one that cannot begin a tag is a validation error. The tags come from <c>posts.tags</c> of the
/// published posts (ADR-0120); the Posts module answers over its own table.
/// </summary>
public sealed partial class TagSuggestionEndpoints : IApiEndpoints
{
    /// <summary>The most tags one answer gives.</summary>
    public const int Limit = 8;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/tags").WithTags("Tags")
            .MapGet("/suggestions", GetAsync)
            .Produces<IReadOnlyList<TagSuggestionView>>()
            .ProducesValidationProblem()
            .WithName("SuggestTags")
            .WithSummary("The tags of published posts that begin with a prefix, the most used first");
    }

    /// <summary>The stored form of a prefix of a tag, or <c>null</c> when no tag begins with it.</summary>
    public static string? Prefix(string? q)
    {
        var word = q?.Trim().TrimStart('#');
        return word is { Length: > 0 and <= Hashtags.MaxLength } && Word().IsMatch(word)
            ? word.ToLowerInvariant()
            : null;
    }

    private static async Task<IResult> GetAsync(string? q, PostsDbContext db, CancellationToken ct)
    {
        if (Prefix(q) is not { } prefix)
        {
            return ApiProblems.Validation(
                new Dictionary<string, string[]>
                {
                    ["q"] = [$"The beginning of a tag: letters, digits and _, at most {Hashtags.MaxLength}."],
                },
                "Not the beginning of a tag.");
        }

        var rows = await db.Database
            .SqlQuery<TagRow>(
                $"""
                SELECT tag AS "Name", count(*)::int AS "Posts"
                FROM posts.posts, unnest(tags) AS tag
                WHERE status = 'Published' AND deleted_at IS NULL AND starts_with(tag, {prefix})
                GROUP BY tag
                ORDER BY count(*) DESC, tag
                LIMIT {Limit}
                """)
            .ToListAsync(ct);
        return TypedResults.Ok<IReadOnlyList<TagSuggestionView>>(
            [.. rows.Select(r => new TagSuggestionView(r.Name, r.Posts))]);
    }

    [GeneratedRegex(@"^[\p{L}\p{M}\p{N}_]+$")]
    private static partial Regex Word();

    private sealed class TagRow
    {
        public string Name { get; init; } = string.Empty;

        public int Posts { get; init; }
    }
}
