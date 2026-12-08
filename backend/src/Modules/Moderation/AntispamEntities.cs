namespace Platform.Modules.Moderation;

/// <summary>The lists of the antispam (E15-08, ADR-0172); the names are those of the API and are never renamed.</summary>
public static class SpamLists
{
    /// <summary>Stop words and phrases: words in a row, an entry ending with <c>*</c> matches the start of a word.</summary>
    public const string StopWord = "stop_word";

    /// <summary>Spam domains: a domain matches itself and every subdomain.</summary>
    public const string SpamDomain = "spam_domain";

    /// <summary>Link shorteners beyond the built-in ones (<see cref="SpamText.BuiltInShorteners"/>).</summary>
    public const string Shortener = "shortener";

    /// <summary>
    /// Obscene words beyond the built-in ones (<see cref="LexiconSet.BuiltIn"/>, E15-18, ADR-0173): a pattern of one
    /// word, <c>слово</c>, <c>корень*</c>, <c>*корень</c> or <c>*корень*</c>.
    /// </summary>
    public const string Profanity = "profanity";

    /// <summary>Insults and rude words beyond the built-in ones, patterns like <see cref="Profanity"/>.</summary>
    public const string Insult = "insult";

    /// <summary>
    /// Exceptions of the vocabulary filter beyond the built-in ones: a word one of them fits is not checked. The list has
    /// no action.
    /// </summary>
    public const string ProfanityAllow = "profanity_allow";

    /// <summary>Every list, in the order of the admin panel.</summary>
    public static IReadOnlyList<string> All { get; } =
        [StopWord, SpamDomain, Shortener, Profanity, Insult, ProfanityAllow];

    /// <summary>The lists of the vocabulary filter: their entries are patterns of one word.</summary>
    public static bool IsLexicon(string list) => list is Profanity or Insult or ProfanityAllow;

    /// <summary>Whether a match of the list does something: every list but the exceptions.</summary>
    public static bool HasAction(string list) => list != ProfanityAllow;

    /// <summary>What a list does by default, before an admin changes it.</summary>
    public static string DefaultAction(string list) =>
        list is SpamDomain or Profanity ? SpamActions.Reject : SpamActions.Review;
}

/// <summary>What a match of a list does (ADR-0172).</summary>
public static class SpamActions
{
    /// <summary>The content is refused at publishing with a neutral message.</summary>
    public const string Reject = "reject";

    /// <summary>The content goes, but waits for a moderator in the review queue.</summary>
    public const string Review = "review";

    /// <summary>
    /// The content goes as usual, visible and in the feeds, and a moderator looks at it in the review queue (#540,
    /// ADR-0181).
    /// </summary>
    public const string Flag = "flag";

    public static IReadOnlyList<string> All { get; } = [Reject, Review, Flag];
}

/// <summary>An entry of a list of the antispam (ADR-0172): unique by its list and its normalized value.</summary>
public sealed class SpamListEntry
{
    private SpamListEntry()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>One of <see cref="SpamLists"/>.</summary>
    public string List { get; private set; } = string.Empty;

    /// <summary>The value as the admin typed it, trimmed.</summary>
    public string Value { get; private set; } = string.Empty;

    /// <summary>The value the content is matched against (<see cref="SpamText.NormalizeEntry"/>).</summary>
    public string Normalized { get; private set; } = string.Empty;

    public Guid AddedBy { get; private set; }

    public DateTimeOffset AddedAt { get; private set; }

    public static SpamListEntry Add(string list, string value, string normalized, Guid by, DateTimeOffset at) =>
        new()
        {
            Id = Guid.CreateVersion7(at),
            List = list,
            Value = value,
            Normalized = normalized,
            AddedBy = by,
            AddedAt = at,
        };
}

/// <summary>The action of a list an admin chose (ADR-0172); a list without a row has its default action.</summary>
public sealed class SpamListSetting
{
    private SpamListSetting()
    {
    }

    /// <summary>One of <see cref="SpamLists"/>.</summary>
    public string List { get; private set; } = string.Empty;

    /// <summary>One of <see cref="SpamActions"/>.</summary>
    public string Action { get; private set; } = string.Empty;

    public Guid ChangedBy { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public static SpamListSetting Of(string list, string action, Guid by, DateTimeOffset at) =>
        new() { List = list, Action = action, ChangedBy = by, ChangedAt = at };

    public void Change(string action, Guid by, DateTimeOffset at)
    {
        Action = action;
        ChangedBy = by;
        ChangedAt = at;
    }
}

/// <summary>
/// The fingerprint of a text the antispam let through (ADR-0172): the hash of its normalized text, its author and its
/// content. Rows older than the longest window are deleted when a new one is written.
/// </summary>
public sealed class SpamFingerprint
{
    private SpamFingerprint()
    {
    }

    public long Id { get; private set; }

    /// <summary>The SHA-256 of the normalized text, in hex.</summary>
    public string Hash { get; private set; } = string.Empty;

    public Guid AuthorAccountId { get; private set; }

    /// <summary>One of <see cref="Contracts.SpamContentKinds"/>.</summary>
    public string ContentKind { get; private set; } = string.Empty;

    public Guid ContentId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public static SpamFingerprint Of(string hash, Guid author, string kind, Guid contentId, DateTimeOffset at) =>
        new() { Hash = hash, AuthorAccountId = author, ContentKind = kind, ContentId = contentId, At = at };
}

/// <summary>The states of an item of the review queue.</summary>
public static class ReviewStatuses
{
    public const string Pending = "pending";

    public const string Approved = "approved";

    public const string Rejected = "rejected";

    /// <summary>Hidden by a moderator (#162, ADR-0177): a post taken off to its author's drafts, a comment kept held.</summary>
    public const string Hidden = "hidden";

    /// <summary>The statuses of a decided item.</summary>
    public static IReadOnlyList<string> Decided { get; } = [Approved, Hidden, Rejected];
}

/// <summary>
/// An item of the review queue (ADR-0172): content the antispam let through to wait for a moderator. A content has at
/// most one pending item (a unique index); a new verdict «to review» of the same content refreshes it.
/// </summary>
public sealed class ReviewItem
{
    /// <summary>The longest excerpt of the content an item keeps.</summary>
    public const int ExcerptMaxLength = 1000;

    private ReviewItem()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>One of <see cref="Contracts.SpamContentKinds"/>.</summary>
    public string ContentKind { get; private set; } = string.Empty;

    public Guid ContentId { get; private set; }

    /// <summary>The post itself, or the one the comment is under.</summary>
    public Guid PostId { get; private set; }

    public Guid AuthorAccountId { get; private set; }

    /// <summary>The beginning of the text, up to <see cref="ExcerptMaxLength"/> characters.</summary>
    public string Excerpt { get; private set; } = string.Empty;

    /// <summary>
    /// The whole text the antispam checked (#162, ADR-0177): a post's title and blocks, a comment's text. Empty for an
    /// item queued before the text was kept; the excerpt stands for it then.
    /// </summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>What matched (<see cref="Contracts.SpamVerdict.Reasons"/>).</summary>
    public List<string> Reasons { get; private set; } = [];

    /// <summary>
    /// Whether the content waits hidden (#540, ADR-0181): a post out of the feeds and the search, a comment hidden from
    /// every read. An item of content only flagged waits visible. Once hidden, a newer verdict keeps it hidden.
    /// </summary>
    public bool Held { get; private set; } = true;

    /// <summary>One of <see cref="ReviewStatuses"/>.</summary>
    public string Status { get; private set; } = ReviewStatuses.Pending;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// For a mailing in private messages (E13-09, ADR-0218): how many people got the text before it was refused;
    /// <c>null</c> for other content, as the two times are.
    /// </summary>
    public int? Recipients { get; private set; }

    /// <summary>When the first of them got it.</summary>
    public DateTimeOffset? FirstSentAt { get; private set; }

    /// <summary>When the last of them got it.</summary>
    public DateTimeOffset? LastSentAt { get; private set; }

    public Guid? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public static ReviewItem Pending(
        string kind,
        Guid contentId,
        Guid postId,
        Guid author,
        string text,
        IEnumerable<string> reasons,
        bool held,
        DateTimeOffset at) =>
        new()
        {
            Id = Guid.CreateVersion7(at),
            ContentKind = kind,
            ContentId = contentId,
            PostId = postId,
            AuthorAccountId = author,
            Excerpt = ExcerptOf(text),
            Text = text.Trim(),
            Reasons = [.. reasons],
            Held = held,
            CreatedAt = at,
        };

    /// <summary>The numbers of the mailing as they are now (E13-09, ADR-0218).</summary>
    public void CountMailing(Contracts.MessageMailing mailing)
    {
        ArgumentNullException.ThrowIfNull(mailing);
        Recipients = mailing.Recipients;
        FirstSentAt = mailing.FirstSentAt;
        LastSentAt = mailing.LastSentAt;
    }

    /// <summary>
    /// A new verdict of the same content: the newer text and reasons; a verdict to hide hides a flagged item, and a
    /// hidden one stays hidden until a moderator decides. A premoderated post (ADR-0188) stays premoderated.
    /// </summary>
    public void Refresh(string text, IEnumerable<string> reasons, bool held)
    {
        var premoderated = Reasons.Contains(Contracts.SpamCheckRequest.PremoderationReason);
        Excerpt = ExcerptOf(text);
        Text = text.Trim();
        Reasons = [.. reasons];
        if (premoderated && !Reasons.Contains(Contracts.SpamCheckRequest.PremoderationReason))
        {
            Reasons.Add(Contracts.SpamCheckRequest.PremoderationReason);
        }

        Held |= held;
    }

    private static string ExcerptOf(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= ExcerptMaxLength ? trimmed : trimmed[..(ExcerptMaxLength - 1)] + "…";
    }
}
