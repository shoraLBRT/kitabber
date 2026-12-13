using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Platform.Modules.Posts;

/// <summary>Where the automatic summary of a post is (E17-11, ADR-0271).</summary>
public enum PostSummaryStatus
{
    /// <summary>Nothing to show: the post is too short, not public or was never asked.</summary>
    None,

    /// <summary>Asked for the post's current text; the workers' pass will generate it.</summary>
    Pending,

    /// <summary>Generated for the post's current text.</summary>
    Ready,

    /// <summary>The provider failed every attempt for the post's current text; the next edit asks again.</summary>
    Failed,
}

/// <summary>
/// The automatic summary of a post (E17-11, ADR-0271): one row per post. <see cref="SourceHash"/> names the text it was
/// asked for, so a repeated event for the same text changes nothing and an edit asks anew. <see cref="Enabled"/> is the
/// author's switch: it outlives the edits and hides the summary at once. <see cref="Version"/> keeps the workers' pass
/// and the events from overwriting each other unseen.
/// </summary>
public sealed class AutoSummary
{
    public Guid PostId { get; init; }

    /// <summary>The author shows the summary; <c>false</c> hides it and stops asking for new ones.</summary>
    public bool Enabled { get; private set; } = true;

    public PostSummaryStatus Status { get; private set; }

    /// <summary>The SHA-256 of the text the summary is (or will be) of; <c>null</c> with <see cref="PostSummaryStatus.None"/>.</summary>
    public string? SourceHash { get; private set; }

    /// <summary>The summary, once generated.</summary>
    public string? Text { get; private set; }

    /// <summary>Which provider generated it (ADR-0271), for the records.</summary>
    public string? Provider { get; private set; }

    /// <summary>The attempts for the current text.</summary>
    public int Attempts { get; private set; }

    /// <summary>When the pass may take it next: the first attempt, a retry after a failure or a lease running out.</summary>
    public DateTimeOffset? DueAt { get; private set; }

    /// <summary>When the last attempt started: the hourly budget counts them.</summary>
    public DateTimeOffset? LastAttemptAt { get; private set; }

    public DateTimeOffset? GeneratedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public int Version { get; private set; }

    public static AutoSummary For(Guid postId, DateTimeOffset now) => new() { PostId = postId, UpdatedAt = now };

    /// <summary>
    /// Asks for a summary of the text named by <paramref name="hash"/>; <c>false</c> when it is already asked, generated or
    /// failed for that text (a repeated event). A summary of an older text is dropped at once.
    /// </summary>
    public bool Request(string hash, DateTimeOffset now)
    {
        if (hash == SourceHash && Status != PostSummaryStatus.None)
        {
            return false;
        }

        SourceHash = hash;
        Status = PostSummaryStatus.Pending;
        Text = null;
        Provider = null;
        GeneratedAt = null;
        Attempts = 0;
        DueAt = now;
        Touch(now);
        return true;
    }

    /// <summary>The post is too short or no longer public: nothing to show, nothing to ask.</summary>
    public void Clear(DateTimeOffset now)
    {
        if (Status == PostSummaryStatus.None && SourceHash is null)
        {
            return;
        }

        Status = PostSummaryStatus.None;
        SourceHash = null;
        Text = null;
        Provider = null;
        GeneratedAt = null;
        Attempts = 0;
        DueAt = null;
        Touch(now);
    }

    /// <summary>The author's switch.</summary>
    public void Switch(bool enabled, DateTimeOffset now)
    {
        if (Enabled == enabled)
        {
            return;
        }

        Enabled = enabled;
        Touch(now);
    }

    /// <summary>The pass takes it: an attempt starts, and the row is leased so no other pass takes it meanwhile.</summary>
    public void Claim(DateTimeOffset now, TimeSpan lease)
    {
        Attempts++;
        LastAttemptAt = now;
        DueAt = now + lease;
        Touch(now);
    }

    /// <summary>The post waits for a moderator out of sight (ADR-0188): its text is not public yet, so it is asked later.</summary>
    public void Postpone(DateTimeOffset until, DateTimeOffset now)
    {
        DueAt = until;
        Touch(now);
    }

    /// <summary>The provider answered for the text named by <paramref name="hash"/>.</summary>
    public void Complete(string hash, string text, string provider, DateTimeOffset now)
    {
        if (hash != SourceHash || Status != PostSummaryStatus.Pending)
        {
            return;
        }

        Status = PostSummaryStatus.Ready;
        Text = text;
        Provider = provider;
        GeneratedAt = now;
        DueAt = null;
        Touch(now);
    }

    /// <summary>The attempt failed: another one later, or none when the attempts are spent.</summary>
    public void Fail(DateTimeOffset now)
    {
        if (Status != PostSummaryStatus.Pending)
        {
            return;
        }

        if (Attempts >= PostSummaryRules.MaxAttempts)
        {
            Status = PostSummaryStatus.Failed;
            DueAt = null;
        }
        else
        {
            DueAt = now + PostSummaryRules.Backoff(Attempts);
        }

        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version++;
    }
}

/// <summary>The rules of the automatic summaries (E17-11, ADR-0271).</summary>
public static partial class PostSummaryRules
{
    /// <summary>The longest summary shown; a longer answer of a provider is cut at a word.</summary>
    public const int MaxLength = 600;

    /// <summary>The attempts for one text of a post before it is given up until the next edit.</summary>
    public const int MaxAttempts = 3;

    /// <summary>How long a post waiting for a moderator waits before the pass looks at it again.</summary>
    public static readonly TimeSpan HeldDelay = TimeSpan.FromMinutes(10);

    /// <summary>
    /// What goes to the provider: the title and the plain text of the blocks (ADR-0094) — the public text of the post and
    /// nothing else: no author, no account, no address.
    /// </summary>
    public static string SourceOf(Post post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var text = PostText.Of(post.Body);
        return string.IsNullOrWhiteSpace(post.Title) ? text.Trim() : $"{post.Title.Trim()}\n\n{text}".Trim();
    }

    /// <summary>Whether a post gets a summary: published, its own text (not a repost), not held and long enough.</summary>
    public static bool IsEligible(Post post, string source, int minLength)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(source);
        return !post.IsDeleted
            && post.Status == PostStatus.Published
            && !post.IsRepost
            && !post.IsHeldByModeration
            && source.Length >= minLength;
    }

    /// <summary>The name of a text: a summary is asked once per text, whatever the number of events.</summary>
    public static string HashOf(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    }

    /// <summary>The pause before attempt <paramref name="attempts"/> + 1: a minute, then two, then four.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Pow(2, Math.Max(0, attempts - 1)));

    /// <summary>How many attempts the pass may start now under the hourly budget.</summary>
    public static int Room(int hourlyLimit, int startedLastHour) => Math.Max(0, hourlyLimit - startedLastHour);

    /// <summary>
    /// A provider's answer as it is shown: spaces collapsed, cut at a word to <see cref="MaxLength"/>; <c>null</c> for an
    /// empty answer, which counts as a failure.
    /// </summary>
    public static string? Clean(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            return null;
        }

        var text = Spaces().Replace(answer, " ").Trim();
        if (text.Length <= MaxLength)
        {
            return text;
        }

        var cut = text[..MaxLength];
        var space = cut.LastIndexOf(' ');
        return $"{(space > MaxLength / 2 ? cut[..space] : cut).TrimEnd(' ', ',', ';', ':', '-')}…";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
