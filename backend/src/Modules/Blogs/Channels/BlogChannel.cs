using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs.Channels;

/// <summary>
/// An outside channel linked to a blog (FR-TG-1, ADR-0003, E19-04): the posts of the channel are carried over into the
/// blog. A channel belongs to one blog at most — its identifier is the key; a blog may have several channels. How the
/// link is made and confirmed is E19-03 (#221).
/// </summary>
public sealed class BlogChannel
{
    /// <summary>The channel in the outside service, for example the Telegram channel id; one blog per channel.</summary>
    public string Channel { get; init; } = string.Empty;

    /// <summary>The blog the channel's posts go to.</summary>
    public Guid SubsiteId { get; init; }

    /// <summary>
    /// The channel's discussion group, whose messages become guest comments (FR-TG-6); <c>null</c> without one. A group
    /// serves one channel.
    /// </summary>
    public string? DiscussionGroup { get; private set; }

    /// <summary>The public link to the channel, when it has one.</summary>
    public string? Url { get; init; }

    /// <summary>When the channel was linked.</summary>
    public DateTimeOffset LinkedAt { get; init; }

    /// <summary>What becomes of a new post of the channel (FR-TG-4, ADR-0242): the author is asked until they choose otherwise.</summary>
    public ChannelRelayMode RelayMode { get; private set; } = ChannelRelayMode.Confirm;

    /// <summary>
    /// Whether the posts carried over from the channel show the link to their original (FR-TG-5, ADR-0244): they do
    /// until the author hides it; the mark «из Telegram» stays either way.
    /// </summary>
    public bool ShowsOriginalLink { get; private set; } = true;

    /// <summary>
    /// Whether the comments of the channel's discussion group are carried over under its posts as guest comments
    /// (FR-TG-6, ADR-0245): not until the author turns them on — they are texts of people who never came to the platform
    /// (ADR-0003, question 5).
    /// </summary>
    public bool TakesGuestComments { get; private set; }

    /// <summary>
    /// Whether the author may announce the posts of the platform in the channel (FR-TG-8, ADR-0257): not until they turn
    /// it on — the bot posts in their channel.
    /// </summary>
    public bool Announces { get; private set; }

    /// <summary>
    /// The topic the channel's new posts go to instead of the blog (FR-TG-7, ADR-0249); <c>null</c> — the blog itself. A
    /// topic hidden or merged since is passed over: the posts go to the blog.
    /// </summary>
    public Guid? TopicId { get; private set; }

    /// <summary>Only the posts with this hashtag are carried (ADR-0249): without <c>#</c>, in lower case; <c>null</c> — any.</summary>
    public string? FilterHashtag { get; private set; }

    /// <summary>The kinds of posts carried (ADR-0249): every kind until the author narrows them.</summary>
    public ChannelContentKinds FilterKinds { get; private set; } = ChannelContentKinds.All;

    /// <summary>The shortest text of a carried post, in characters (ADR-0249); 0 — any.</summary>
    public int FilterMinLength { get; private set; }

    /// <summary>The filter as the relay applies it.</summary>
    public ChannelFilter CurrentFilter() => new(FilterHashtag, FilterKinds, FilterMinLength);

    /// <summary>A link of <paramref name="channel"/> to the blog <paramref name="subsiteId"/>.</summary>
    public static BlogChannel Link(Guid subsiteId, string channel, Uri? url, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        if (subsiteId == Guid.Empty)
        {
            throw new ArgumentException("A channel is linked to a blog.", nameof(subsiteId));
        }

        return new BlogChannel { Channel = channel.Trim(), SubsiteId = subsiteId, Url = url?.AbsoluteUri, LinkedAt = now };
    }

    /// <summary>The author chooses what becomes of the channel's new posts.</summary>
    public void ChangeRelayMode(ChannelRelayMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "An unknown mode of the relay.");
        }

        RelayMode = mode;
    }

    /// <summary>The author shows or hides the link to the original on the channel's posts.</summary>
    public void ChangeOriginalLink(bool shown) => ShowsOriginalLink = shown;

    /// <summary>The author turns the guest comments from the channel's discussion group on or off.</summary>
    public void ChangeGuestComments(bool taken) => TakesGuestComments = taken;

    /// <summary>The author turns the announcements of their posts in the channel on or off.</summary>
    public void ChangeAnnouncements(bool announced) => Announces = announced;

    /// <summary>The author sends the channel's new posts to a topic, or back to the blog with <c>null</c>.</summary>
    public void ChangeTopic(Guid? topicId) => TopicId = topicId == Guid.Empty ? null : topicId;

    /// <summary>The author narrows which new posts are carried; the filter is checked by <see cref="BlogChannelRules"/> first.</summary>
    public void ChangeFilter(ChannelFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Kinds == ChannelContentKinds.None || (filter.Kinds & ~ChannelContentKinds.All) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(filter), filter.Kinds, "A filter lets at least one known kind through.");
        }

        FilterHashtag = filter.Hashtag;
        FilterKinds = filter.Kinds;
        FilterMinLength = filter.MinLength;
    }

    /// <summary>The discussion group of the channel; <c>null</c> once the channel has none.</summary>
    public void ChangeDiscussionGroup(string? group) =>
        DiscussionGroup = string.IsNullOrWhiteSpace(group) ? null : group.Trim();
}

/// <summary>The limits of a linked channel, as for the sources of posts.</summary>
public static class BlogChannelRules
{
    /// <summary>The longest channel and group identifiers.</summary>
    public const int KeyMaxLength = 128;

    /// <summary>The longest link to a channel.</summary>
    public const int UrlMaxLength = 2048;

    /// <summary>The longest hashtag of a filter, as Telegram's own limit on a hashtag's length is near it.</summary>
    public const int HashtagMaxLength = 64;

    /// <summary>The largest shortest length of a filter: a Telegram post is at most 4096 characters.</summary>
    public const int MinLengthMax = 4096;

    /// <summary>The names of <see cref="ChannelContentKinds"/> in the API, in the order the settings show them.</summary>
    public static readonly IReadOnlyList<(ChannelContentKinds Kind, string Name)> KindNames =
    [
        (ChannelContentKinds.Text, "text"),
        (ChannelContentKinds.Photo, "photo"),
        (ChannelContentKinds.Video, "video"),
        (ChannelContentKinds.Poll, "poll"),
        (ChannelContentKinds.File, "file"),
    ];

    /// <summary>
    /// A hashtag as the filter keeps it: trimmed, without the leading <c>#</c>, in lower case; <c>null</c> for an empty one.
    /// <paramref name="valid"/> is <c>false</c> when it holds anything but letters, digits and <c>_</c> or is too long.
    /// </summary>
    public static string? NormalizeHashtag(string? hashtag, out bool valid)
    {
        var tag = hashtag?.Trim().TrimStart('#').ToLowerInvariant();
        if (string.IsNullOrEmpty(tag))
        {
            valid = true;
            return null;
        }

        valid = tag.Length <= HashtagMaxLength && tag.All(c => char.IsLetterOrDigit(c) || c == '_');
        return valid ? tag : null;
    }

    /// <summary>The kinds named in the API; <c>null</c> when a name is unknown or none is given.</summary>
    public static ChannelContentKinds? ParseKinds(IEnumerable<string>? names)
    {
        var kinds = ChannelContentKinds.None;
        foreach (var name in names ?? [])
        {
            var known = KindNames.FirstOrDefault(k => string.Equals(k.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (known.Name is null)
            {
                return null;
            }

            kinds |= known.Kind;
        }

        return kinds == ChannelContentKinds.None ? null : kinds;
    }

    /// <summary>The names of <paramref name="kinds"/> in the API.</summary>
    public static IReadOnlyList<string> KindsOf(ChannelContentKinds kinds) =>
        [.. KindNames.Where(k => kinds.HasFlag(k.Kind)).Select(k => k.Name)];
}
