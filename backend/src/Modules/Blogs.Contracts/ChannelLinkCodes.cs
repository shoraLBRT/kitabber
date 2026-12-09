using System.Text.RegularExpressions;

namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// The one-time codes that link a channel to a blog (FR-TG-1, ADR-0238), such as <c>K7QD-3MZP-WX4H</c>. The code is a
/// post of the channel, so whoever carries the channel's posts over leaves out a post that is nothing but codes.
/// </summary>
public static partial class ChannelLinkCodes
{
    /// <summary>A code anywhere in a text, in any case: 12 characters without 0/O/1/I, in three groups of four.</summary>
    [GeneratedRegex(
        "(?<![A-Za-z0-9])[A-HJ-NP-Za-hj-np-z2-9]{4}-[A-HJ-NP-Za-hj-np-z2-9]{4}-[A-HJ-NP-Za-hj-np-z2-9]{4}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant)]
    public static partial Regex Pattern();

    /// <summary>Whether <paramref name="text"/> holds at least one code and nothing else but spaces and punctuation.</summary>
    public static bool IsOnlyCodes(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && Pattern().IsMatch(text)
        && Pattern().Replace(text, string.Empty).All(c => char.IsWhiteSpace(c) || char.IsPunctuation(c));
}
