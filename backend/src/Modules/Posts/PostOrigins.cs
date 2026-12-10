using System.Globalization;
using Microsoft.AspNetCore.Http;
using Platform.Http.Problems;

namespace Platform.Modules.Posts;

/// <summary>
/// The filter of the feeds by origin (FR-TG-5, E19-12, ADR-0244): <c>origin=telegram</c> keeps the posts carried over from
/// Telegram, <c>origin=native</c> the posts written on the platform; without it, every post.
/// </summary>
public static class PostOrigins
{
    /// <summary>The name of a native post in the API, as <see cref="PostView.Origin"/> gives it.</summary>
    public const string Native = "native";

    /// <summary>The name of a post carried over from Telegram in the API.</summary>
    public const string Telegram = "telegram";

    /// <summary>What a reader is told about an unknown origin.</summary>
    public const string Refusal = "The origin is native or telegram.";

    /// <summary>The origin <paramref name="origin"/> names, in any case; <c>null</c> without one.</summary>
    /// <exception cref="ApiProblemException">400 with the field <c>origin</c> for an unknown name.</exception>
    public static PostOrigin? Parse(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return null;
        }

        if (string.Equals(origin.Trim(), Native, StringComparison.OrdinalIgnoreCase))
        {
            return PostOrigin.Native;
        }

        if (string.Equals(origin.Trim(), Telegram, StringComparison.OrdinalIgnoreCase))
        {
            return PostOrigin.Telegram;
        }

        var problem = new ApiProblemException(
            StatusCodes.Status400BadRequest, ApiErrorCodes.ValidationFailed, "Validation failed");
        problem.Extensions["errors"] = new Dictionary<string, string[]> { ["origin"] = [Refusal] };
        throw problem;
    }

    /// <summary>The name of the feed of <paramref name="feed"/> filtered by <paramref name="origin"/> in the cache.</summary>
    public static string CacheName(string feed, PostOrigin? origin) => origin switch
    {
        PostOrigin.Native => string.Create(CultureInfo.InvariantCulture, $"{feed}:{Native}"),
        PostOrigin.Telegram => string.Create(CultureInfo.InvariantCulture, $"{feed}:{Telegram}"),
        _ => feed,
    };

    /// <summary><paramref name="posts"/> of <paramref name="origin"/>; all of them without one.</summary>
    public static IQueryable<Post> OfOrigin(this IQueryable<Post> posts, PostOrigin? origin) =>
        origin is { } kept ? posts.Where(p => p.Origin == kept) : posts;
}
