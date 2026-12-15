namespace Platform.Modules.Comments.Contracts;

/// <summary>What other modules' demo data may rely on (ADR-0009): the demo comments the Comments seeder writes.</summary>
public static class CommentsDemo
{
    /// <summary>The kind of the demo comments' identifiers in <c>SeedData.Id</c>.</summary>
    public const string CommentKind = "comment";

    /// <summary>
    /// How many comments a commented demo post has: the <c>n</c>-th comment is under the demo post
    /// <c>n / CommentsPerPost</c>, written by the demo account <c>IdentityDemo.AccountOf</c> of the post's community.
    /// </summary>
    public const int CommentsPerPost = 6;

    /// <summary>How many demo posts have comments at the default scale; a scaled seed comments on every post.</summary>
    public const int CommentedPosts = 10;
}
