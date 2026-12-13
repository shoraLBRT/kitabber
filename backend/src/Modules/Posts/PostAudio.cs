namespace Platform.Modules.Posts;

/// <summary>Where the reading of a post aloud is (E17-12, ADR-0272).</summary>
public enum PostAudioStatus
{
    /// <summary>Nothing to play: the post is too short or too long, not public, turned off or never asked.</summary>
    None,

    /// <summary>Asked for the post's current text; the workers' pass will make it.</summary>
    Pending,

    /// <summary>Made for the post's current text and kept in the media storage.</summary>
    Ready,

    /// <summary>The provider failed every attempt for the post's current text; the next edit asks again.</summary>
    Failed,
}

/// <summary>
/// The reading of a post aloud (E17-12, ADR-0272): one row per post. The audio itself is a file of the media storage
/// (<see cref="MediaId"/>), made once per text — <see cref="SourceHash"/> names it — and dropped when the text changes,
/// the post stops being public or the author turns the reading off. The methods that drop a file return its identifier:
/// the caller removes it from the storage. <see cref="Enabled"/> is the author's switch; <see cref="Version"/> keeps the
/// workers' pass and the events from overwriting each other unseen.
/// </summary>
public sealed class PostAudio
{
    public Guid PostId { get; init; }

    /// <summary>The author lets the post be read aloud; <c>false</c> hides the reading and stops asking for new ones.</summary>
    public bool Enabled { get; private set; } = true;

    public PostAudioStatus Status { get; private set; }

    /// <summary>The SHA-256 of the text the reading is (or will be) of; <c>null</c> with <see cref="PostAudioStatus.None"/>.</summary>
    public string? SourceHash { get; private set; }

    /// <summary>The audio file in the media storage, once made.</summary>
    public Guid? MediaId { get; private set; }

    /// <summary>Which provider made it (ADR-0272), for the records.</summary>
    public string? Provider { get; private set; }

    /// <summary>The voice it was read in; empty for the provider's default.</summary>
    public string? Voice { get; private set; }

    /// <summary>The attempts for the current text.</summary>
    public int Attempts { get; private set; }

    /// <summary>When the pass may take it next: the first attempt, a retry after a failure or a lease running out.</summary>
    public DateTimeOffset? DueAt { get; private set; }

    /// <summary>When the last attempt started: the hourly budget counts them.</summary>
    public DateTimeOffset? LastAttemptAt { get; private set; }

    public DateTimeOffset? GeneratedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public int Version { get; private set; }

    public static PostAudio For(Guid postId, DateTimeOffset now) => new() { PostId = postId, UpdatedAt = now };

    /// <summary>
    /// Asks for a reading of the text named by <paramref name="hash"/>; nothing changes when it is already asked, made or
    /// failed for that text (a repeated event). Returns the file of an older text, which is dropped.
    /// </summary>
    public Guid? Request(string hash, DateTimeOffset now)
    {
        if (hash == SourceHash && Status != PostAudioStatus.None)
        {
            return null;
        }

        var dropped = MediaId;
        SourceHash = hash;
        Status = PostAudioStatus.Pending;
        MediaId = null;
        Provider = null;
        Voice = null;
        GeneratedAt = null;
        Attempts = 0;
        DueAt = now;
        Touch(now);
        return dropped;
    }

    /// <summary>
    /// The post is too short, too long, no longer public, or the author turned the reading off: nothing to play, nothing
    /// to ask. Returns the dropped file.
    /// </summary>
    public Guid? Clear(DateTimeOffset now)
    {
        if (Status == PostAudioStatus.None && SourceHash is null && MediaId is null)
        {
            return null;
        }

        var dropped = MediaId;
        Status = PostAudioStatus.None;
        SourceHash = null;
        MediaId = null;
        Provider = null;
        Voice = null;
        GeneratedAt = null;
        Attempts = 0;
        DueAt = null;
        Touch(now);
        return dropped;
    }

    /// <summary>The author's switch; the file of a reading turned off is dropped by the workers (<see cref="Clear"/>).</summary>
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

    /// <summary>
    /// The provider read the text named by <paramref name="hash"/> and the file is stored as <paramref name="mediaId"/>;
    /// <c>false</c> when the row no longer waits for that text, and the caller removes the file.
    /// </summary>
    public bool Complete(string hash, Guid mediaId, string provider, string voice, DateTimeOffset now)
    {
        if (hash != SourceHash || Status != PostAudioStatus.Pending || !Enabled)
        {
            return false;
        }

        Status = PostAudioStatus.Ready;
        MediaId = mediaId;
        Provider = provider;
        Voice = voice;
        GeneratedAt = now;
        DueAt = null;
        Touch(now);
        return true;
    }

    /// <summary>The attempt failed: another one later, or none when the attempts are spent.</summary>
    public void Fail(DateTimeOffset now)
    {
        if (Status != PostAudioStatus.Pending)
        {
            return;
        }

        if (Attempts >= PostAudioRules.MaxAttempts)
        {
            Status = PostAudioStatus.Failed;
            DueAt = null;
        }
        else
        {
            DueAt = now + PostAudioRules.Backoff(Attempts);
        }

        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version++;
    }
}

/// <summary>The rules of the readings of posts aloud (E17-12, ADR-0272).</summary>
public static class PostAudioRules
{
    /// <summary>The attempts for one text of a post before it is given up until the next edit.</summary>
    public const int MaxAttempts = 3;

    /// <summary>How long a post waiting for a moderator waits before the pass looks at it again.</summary>
    public static readonly TimeSpan HeldDelay = TimeSpan.FromMinutes(10);

    /// <summary>
    /// What goes to the provider: the same public text as for the summary (ADR-0271) — the title and the plain text of
    /// the blocks, without the author, the account or any address.
    /// </summary>
    public static string SourceOf(Post post) => PostSummaryRules.SourceOf(post);

    /// <summary>
    /// Whether a post is read aloud: published, its own text (not a repost), not held, and from
    /// <paramref name="minLength"/> to <paramref name="maxLength"/> characters long.
    /// </summary>
    public static bool IsEligible(Post post, string source, int minLength, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(source);
        return PostSummaryRules.IsEligible(post, source, minLength) && source.Length <= maxLength;
    }

    /// <summary>The name of a text: a reading is made once per text, whatever the number of events.</summary>
    public static string HashOf(string source) => PostSummaryRules.HashOf(source);

    /// <summary>The pause before attempt <paramref name="attempts"/> + 1: a minute, then two, then four.</summary>
    public static TimeSpan Backoff(int attempts) => PostSummaryRules.Backoff(attempts);

    /// <summary>How many attempts the pass may start now under the hourly budget.</summary>
    public static int Room(int hourlyLimit, int startedLastHour) => PostSummaryRules.Room(hourlyLimit, startedLastHour);

    /// <summary>Where the player takes the file: the public audio route of the Media module (ADR-0158).</summary>
    public static string PathOf(Guid mediaId) => $"/api/v1/media/{mediaId:D}/audio";
}
