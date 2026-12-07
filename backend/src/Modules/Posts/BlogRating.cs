namespace Platform.Modules.Posts;

/// <summary>
/// The periods of the rating of blogs (E14-04, ADR-0206), counted back from now; the place is compared with the place in
/// the period of the same length right before it.
/// </summary>
public static class BlogRatingPeriods
{
    public const string Week = "week";
    public const string Month = "month";

    /// <summary>The longest name of a period, for the column.</summary>
    public const int NameMaxLength = 8;

    /// <summary>Every period.</summary>
    public static readonly IReadOnlyList<string> Names = [Month, Week];

    /// <summary>How long the period <paramref name="name"/> is. Throws for a name that is not a period.</summary>
    public static TimeSpan Length(string name) => name switch
    {
        Week or Month => TopPeriods.Length(name)!.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a period of the rating of blogs."),
    };

    /// <summary>Whether <paramref name="name"/> is a period (lower case, as in the address).</summary>
    public static bool IsPeriod(string? name) => name is not null && Names.Contains(name, StringComparer.Ordinal);
}

/// <summary>What an author's posts of a period gathered.</summary>
/// <param name="AccountId">The author: the owner of the personal blog.</param>
/// <param name="Rating">The sum of the ratings of the posts (ADR-0081).</param>
/// <param name="Posts">How many posts of the period there are, those without reactions too.</param>
public sealed record BlogScore(Guid AccountId, long Rating, int Posts);

/// <summary>A place in the rating.</summary>
/// <param name="Score">The author and what their posts gathered.</param>
/// <param name="Place">The place, from 1.</param>
/// <param name="PreviousPlace">The place in the period before; <c>null</c> when the blog had none.</param>
public sealed record BlogPlace(BlogScore Score, int Place, int? PreviousPlace);

/// <summary>
/// The formula of the rating of blogs (E14-04, ADR-0206): a blog's rating is the sum of the ratings of its author's
/// posts of the period. A higher rating is a higher place; between equal ratings the one gathered with fewer posts is
/// higher, then the older account, so the places never depend on the order of reading. A blog that gathered nothing has
/// no place.
/// </summary>
public static class BlogRatingFormula
{
    /// <summary>How many places are kept and shown: the rating is a top, not a list of every blog.</summary>
    public const int Size = 100;

    /// <summary>The first <see cref="Size"/> places by <paramref name="current"/>, compared with <paramref name="previous"/>.</summary>
    public static IReadOnlyList<BlogPlace> Rank(IEnumerable<BlogScore> current, IEnumerable<BlogScore> previous)
    {
        // Every place of the period before, not only the first: a blog that rose from the 150th place rose by 50 and more.
        var before = Order(previous).Select((s, i) => (s.AccountId, Place: i + 1)).ToDictionary(p => p.AccountId, p => p.Place);
        return
        [
            .. Order(current).Take(Size).Select((s, i) => new BlogPlace(
                s, i + 1, before.TryGetValue(s.AccountId, out var place) ? place : null)),
        ];
    }

    private static IOrderedEnumerable<BlogScore> Order(IEnumerable<BlogScore> scores) =>
        scores.Where(s => s.Rating > 0)
            .OrderByDescending(s => s.Rating).ThenBy(s => s.Posts).ThenBy(s => s.AccountId);
}

/// <summary>A stored place of the rating of blogs (ADR-0206): the last pass replaces the rows of the one before.</summary>
public sealed class BlogRatingRow
{
    /// <summary>One of <see cref="BlogRatingPeriods"/>.</summary>
    public required string Period { get; init; }

    public int Place { get; init; }

    /// <summary>The owner of the personal blog.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The place in the period before; <c>null</c> when the blog had none.</summary>
    public int? PreviousPlace { get; init; }

    public long Rating { get; init; }

    public int Posts { get; init; }

    public DateTimeOffset ComputedAt { get; init; }
}
