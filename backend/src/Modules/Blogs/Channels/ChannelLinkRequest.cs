using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Platform.Modules.Blogs.Channels;

/// <summary>
/// A link of a channel to a blog being made (FR-TG-1, ADR-0238): the author got a one-time code, publishes it in the
/// channel, where the bridge's bot is an administrator, and confirms the channel the code was seen in. Posting in a
/// channel is an administrator's right, so the code in a channel's post proves the rights; the author's confirmation
/// guards against the code copied into someone else's channel. One open request per blog: a new one replaces it.
/// </summary>
public sealed class ChannelLinkRequest
{
    /// <summary>The blog the channel will go to; the key.</summary>
    public Guid SubsiteId { get; init; }

    /// <summary>The account that asked for the code: the owner of the blog.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The one-time code, <see cref="ChannelLinkRules.CodeLength"/> characters in groups of four.</summary>
    public string Code { get; init; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>After this the code is not taken and the channel seen with it is not linked.</summary>
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>The channel the code was published in; <c>null</c> until it is seen there.</summary>
    public string? Channel { get; private set; }

    /// <summary>The channel's title at the time the code was seen.</summary>
    public string? ChannelTitle { get; private set; }

    /// <summary>The public link to the channel, when it has a public name.</summary>
    public string? ChannelUrl { get; private set; }

    public DateTimeOffset? SeenAt { get; private set; }

    /// <summary>A new request with a fresh code for the blog of <paramref name="accountId"/>.</summary>
    public static ChannelLinkRequest Create(Guid subsiteId, Guid accountId, DateTimeOffset now) => new()
    {
        SubsiteId = subsiteId,
        AccountId = accountId,
        Code = ChannelLinkRules.NewCode(),
        CreatedAt = now,
        ExpiresAt = now + ChannelLinkRules.CodeLifetime,
    };

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    /// <summary>
    /// Notes the channel the code was published in; the first channel wins, so a copy of the code in another channel
    /// changes nothing. <c>false</c> when the request is expired or already has its channel.
    /// </summary>
    public bool See(string channel, string title, Uri? url, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        if (Channel is not null || IsExpired(now))
        {
            return false;
        }

        Channel = channel.Trim();
        ChannelTitle = ChannelLinkRules.Clip(title, ChannelLinkRules.TitleMaxLength);
        ChannelUrl = url?.AbsoluteUri;
        SeenAt = now;
        return true;
    }
}

/// <summary>The rules of the link codes (ADR-0238), apart from the database.</summary>
public static partial class ChannelLinkRules
{
    /// <summary>How long a code is good: enough to add the bot to the channel and publish the code.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromHours(24);

    /// <summary>The characters of a code: no 0/O, 1/I, so that a person retypes it without a mistake.</summary>
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>The characters of a code without the dashes: 60 random bits.</summary>
    public const int CodeLength = 12;

    /// <summary>The longest code as stored, with the dashes.</summary>
    public const int CodeMaxLength = 16;

    /// <summary>The longest channel title kept.</summary>
    public const int TitleMaxLength = 256;

    /// <summary>A message names at most this many codes to look for; more is not a link.</summary>
    public const int MaxCodesPerMessage = 3;

    /// <summary>A fresh code, such as <c>K7QD-3MZP-WX4H</c>.</summary>
    public static string NewCode()
    {
        var chars = new char[CodeLength];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return string.Join('-', new string(chars, 0, 4), new string(chars, 4, 4), new string(chars, 8, 4));
    }

    /// <summary>
    /// The codes a message's text names, in the stored form (upper case, with dashes), at most
    /// <see cref="MaxCodesPerMessage"/>; the code may stand anywhere in the text, in any case.
    /// </summary>
    public static IReadOnlyList<string> CodesIn(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return CodePattern().Matches(text)
            .Select(m => m.Value.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxCodesPerMessage)
            .ToList();
    }

    /// <summary>The public link of a channel with a public name; <c>null</c> for a private one.</summary>
    public static Uri? ChannelUrl(string? username) =>
        string.IsNullOrWhiteSpace(username) ? null : new Uri($"https://t.me/{username.Trim().TrimStart('@')}");

    internal static string Clip(string? text, int max)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    [GeneratedRegex(
        "(?<![A-Za-z0-9])[A-HJ-NP-Za-hj-np-z2-9]{4}-[A-HJ-NP-Za-hj-np-z2-9]{4}-[A-HJ-NP-Za-hj-np-z2-9]{4}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
