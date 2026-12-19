namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// The order of «Моя лента» (E08-04a, FR-FEED, ADR-0089). The Posts module applies it; the Preferences module remembers
/// the reader's choice.
/// </summary>
public enum MyFeedSort
{
    /// <summary>Newest first.</summary>
    Date = 1,

    /// <summary>By hotness, highest first, as the popular feed is (ADR-0086).</summary>
    Popular = 2,
}

/// <summary>The names of <see cref="MyFeedSort"/> in the API.</summary>
public static class MyFeedSorts
{
    /// <summary>The order for its API name (case-insensitive), or <c>null</c> for anything else.</summary>
    public static MyFeedSort? Parse(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "date" => MyFeedSort.Date,
        "popular" => MyFeedSort.Popular,
        _ => null,
    };

    /// <summary>The API name of an order.</summary>
    public static string NameOf(MyFeedSort sort) => sort switch
    {
        MyFeedSort.Popular => "popular",
        _ => "date",
    };

    /// <summary>The message of a refused order.</summary>
    public static string Refusal { get; } = "The order is one of: date, popular.";
}
