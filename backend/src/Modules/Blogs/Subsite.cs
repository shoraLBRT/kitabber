using System.Globalization;
using System.Text.RegularExpressions;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs;

/// <summary>What a <see cref="Subsite"/> is (FR-PROFILE, as on DTF: one entity with a type).</summary>
public enum SubsiteType
{
    /// <summary>The personal blog of an account: every account has exactly one.</summary>
    Personal = 1,

    /// <summary>A topic (FR-TOPIC, ADR-0082): many authors post into it; it has an owner who runs it.</summary>
    Topic = 2,
}

/// <summary>
/// A blog (ADR-0025): the personal blog of an account or a topic. The owner is known only by the account_id
/// (FR-ID-1); the name, the description and the nickname are the profile people see.
/// </summary>
public sealed class Subsite
{
    public Guid Id { get; init; }

    public SubsiteType Type { get; init; }

    /// <summary>
    /// The account whose personal blog this is, or the owner of a topic (E11-01, ADR-0082). Only a topic made before the
    /// owners came may have none. A topic changes hands only when the person it is offered to accepts it (E11-12,
    /// ADR-0121, <see cref="TransferTo"/>).
    /// </summary>
    public Guid? OwnerAccountId { get; internal set; }

    /// <summary>
    /// The rules of a topic (E11-12, ADR-0121): plain text its owner writes, at most <see cref="SubsiteRules.RulesMaxLength"/>
    /// characters; <c>null</c> when there are none. A personal blog has none.
    /// </summary>
    public string? Rules { get; private set; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The name, at most <see cref="SubsiteRules.NameMaxLength"/> characters; <c>null</c> until it is set.</summary>
    public string? Name { get; private set; }

    /// <summary>The description, at most <see cref="SubsiteRules.DescriptionMaxLength"/> characters.</summary>
    public string? Description { get; private set; }

    /// <summary>The short address in lower case (<see cref="SubsiteRules.NormalizeNickname"/>); <c>null</c> until it is set.</summary>
    public string? Nickname { get; private set; }

    /// <summary>
    /// The avatar: an image uploaded through the Media module (ADR-0034), already cropped by the client; <c>null</c>
    /// until it is set. Only the identifier is kept here, the file stays in the schema <c>media</c>.
    /// </summary>
    public Guid? AvatarMediaId { get; private set; }

    /// <summary>
    /// The cover (E04-04, ADR-0079): an image uploaded through the Media module, kept whole; <c>null</c> until it is set.
    /// </summary>
    public Guid? CoverMediaId { get; private set; }

    /// <summary>
    /// Which part of the cover the header shows (ADR-0079): the vertical offset in percent, from 0 (the top edge of the
    /// picture) to 100 (the bottom edge), as CSS <c>object-position</c> reads it; <see cref="SubsiteRules.CoverPositionDefault"/>
    /// without a cover.
    /// </summary>
    public int CoverPosition { get; private set; } = SubsiteRules.CoverPositionDefault;

    /// <summary>
    /// A topic named <paramref name="name"/> at the address <paramref name="nickname"/>, owned by
    /// <paramref name="ownerAccountId"/> (E11-01, ADR-0082). Topics are made by the administration (FR-TOPIC) and, later,
    /// by people (E11-11, #77); until those tools come, only the demo data and the tests make them.
    /// </summary>
    public static Subsite CreateTopic(string name, string nickname, Guid ownerAccountId, DateTimeOffset createdAt)
    {
        if (ownerAccountId == Guid.Empty)
        {
            throw new ArgumentException("A topic needs its owner's account_id.", nameof(ownerAccountId));
        }

        var topic = new Subsite
        {
            Id = Guid.CreateVersion7(createdAt),
            Type = SubsiteType.Topic,
            OwnerAccountId = ownerAccountId,
            CreatedAt = createdAt,
        };
        topic.Rename(name);
        topic.SetNickname(nickname);
        return topic;
    }

    /// <summary>The personal blog of <paramref name="ownerAccountId"/>, created at <paramref name="createdAt"/>, with an empty profile.</summary>
    public static Subsite CreatePersonal(Guid ownerAccountId, DateTimeOffset createdAt)
    {
        if (ownerAccountId == Guid.Empty)
        {
            throw new ArgumentException("A personal blog needs its owner's account_id.", nameof(ownerAccountId));
        }

        return new Subsite
        {
            Id = Guid.CreateVersion7(createdAt),
            Type = SubsiteType.Personal,
            OwnerAccountId = ownerAccountId,
            CreatedAt = createdAt,
        };
    }

    /// <summary>Sets the name (trimmed; empty clears it). Throws when it is longer than the rule allows.</summary>
    public void Rename(string? name)
    {
        var value = SubsiteRules.Clean(name);
        if (!SubsiteRules.IsValidName(value))
        {
            throw new ArgumentException($"The name is longer than {SubsiteRules.NameMaxLength} characters.", nameof(name));
        }

        Name = value;
    }

    /// <summary>Sets the description (trimmed; empty clears it). Throws when it is longer than the rule allows.</summary>
    public void Describe(string? description)
    {
        var value = SubsiteRules.Clean(description);
        if (!SubsiteRules.IsValidDescription(value))
        {
            throw new ArgumentException(
                $"The description is longer than {SubsiteRules.DescriptionMaxLength} characters.", nameof(description));
        }

        Description = value;
    }

    /// <summary>Sets the rules of a topic (trimmed; empty clears them). Throws when they are too long or this is not a topic.</summary>
    public void SetRules(string? rules)
    {
        if (Type != SubsiteType.Topic)
        {
            throw new InvalidOperationException("Only a topic has rules.");
        }

        var value = SubsiteRules.Clean(rules);
        if (!SubsiteRules.IsValidRules(value))
        {
            throw new ArgumentException($"The rules are longer than {SubsiteRules.RulesMaxLength} characters.", nameof(rules));
        }

        Rules = value;
    }

    /// <summary>
    /// Hands a topic to <paramref name="accountId"/> (E11-12, ADR-0121): called when the person the owner offered it to
    /// accepts. A personal blog never changes its owner.
    /// </summary>
    public void TransferTo(Guid accountId)
    {
        if (Type != SubsiteType.Topic)
        {
            throw new InvalidOperationException("Only a topic changes its owner.");
        }

        if (accountId == Guid.Empty)
        {
            throw new ArgumentException("A topic needs its owner's account_id.", nameof(accountId));
        }

        OwnerAccountId = accountId;
    }

    /// <summary>
    /// The administration hid the topic (E15-12, ADR-0176): it is out of the catalogue, the search and the feeds, its page
    /// is not found, and nobody posts or subscribes in it. The posts stay as they are. A merged topic is hidden for good.
    /// </summary>
    public bool HiddenByAdmin { get; private set; }

    /// <summary>
    /// The topic this one was merged into (E15-12, ADR-0176); <c>null</c> while it is not. A merged topic has no posts,
    /// subscribers or address of its own: its addresses and its id lead to that topic.
    /// </summary>
    public Guid? MergedIntoId { get; private set; }

    /// <summary>Hides or shows the topic (ADR-0176). Throws for a personal blog and for a merged topic.</summary>
    public void SetHiddenByAdmin(bool hidden)
    {
        if (Type != SubsiteType.Topic)
        {
            throw new InvalidOperationException("Only a topic is hidden by the administration.");
        }

        if (MergedIntoId is not null)
        {
            throw new InvalidOperationException("A merged topic stays hidden.");
        }

        HiddenByAdmin = hidden;
    }

    /// <summary>
    /// The administration's rename of a topic (ADR-0176): the name and the nickname at once, with no wait between
    /// changes of the nickname. Whether the nickname is taken or reserved is checked by the caller. Returns the nickname
    /// the topic had before, or <c>null</c> when it did not change.
    /// </summary>
    public string? RenameByAdmin(string name, string nickname)
    {
        if (Type != SubsiteType.Topic || MergedIntoId is not null)
        {
            throw new InvalidOperationException("Only a topic that is not merged is renamed by the administration.");
        }

        var value = SubsiteRules.NormalizeNickname(nickname)
            ?? throw new ArgumentException("Not a nickname the platform accepts.", nameof(nickname));
        Rename(name);
        if (value == Nickname)
        {
            return null;
        }

        var former = Nickname;
        Nickname = value;
        return former;
    }

    /// <summary>
    /// Merges the topic into <paramref name="intoId"/> (ADR-0176): it loses its address and stays hidden for good.
    /// Returns the nickname it had, which the caller hands to the other topic. Throws for a personal blog, for a merged
    /// topic and for a merge into itself.
    /// </summary>
    public string? MergeInto(Guid intoId)
    {
        if (Type != SubsiteType.Topic || MergedIntoId is not null)
        {
            throw new InvalidOperationException("Only a topic that is not merged is merged.");
        }

        if (intoId == Guid.Empty || intoId == Id)
        {
            throw new ArgumentException("A topic is merged into another topic.", nameof(intoId));
        }

        var former = Nickname;
        Nickname = null;
        HiddenByAdmin = true;
        MergedIntoId = intoId;
        return former;
    }

    /// <summary>
    /// Sets the avatar to the uploaded image <paramref name="mediaId"/>, or removes it with <c>null</c>. Whether the file
    /// is an image of the owner is checked by the caller through <c>IMediaLibrary</c> (ADR-0034).
    /// </summary>
    public void SetAvatar(Guid? mediaId)
    {
        if (mediaId == Guid.Empty)
        {
            throw new ArgumentException("Not a media file identifier.", nameof(mediaId));
        }

        AvatarMediaId = mediaId;
    }

    /// <summary>
    /// Sets the cover to the uploaded image <paramref name="mediaId"/> shown at <paramref name="position"/> (ADR-0079).
    /// Whether the file is an image of the owner is checked by the caller through <c>IMediaLibrary</c>.
    /// </summary>
    public void SetCover(Guid mediaId, int position)
    {
        if (mediaId == Guid.Empty)
        {
            throw new ArgumentException("Not a media file identifier.", nameof(mediaId));
        }

        if (!SubsiteRules.IsValidCoverPosition(position))
        {
            throw new ArgumentOutOfRangeException(
                nameof(position), position, $"The cover position is from 0 to {SubsiteRules.CoverPositionMax}.");
        }

        CoverMediaId = mediaId;
        CoverPosition = position;
    }

    /// <summary>Removes the cover; the header shows the plain background again.</summary>
    public void RemoveCover()
    {
        CoverMediaId = null;
        CoverPosition = SubsiteRules.CoverPositionDefault;
    }

    /// <summary>
    /// Sets the nickname without counting it as a change: for topics, the demo data and the tests. Only its form is
    /// checked here; whether it is taken or reserved is checked by the caller (<see cref="BlogAddresses"/>).
    /// </summary>
    public void SetNickname(string? nickname)
    {
        var value = SubsiteRules.NormalizeNickname(nickname)
            ?? throw new ArgumentException("Not a nickname the platform accepts.", nameof(nickname));
        Nickname = value;
    }

    /// <summary>
    /// When the owner last changed the nickname (E04-05, ADR-0090); <c>null</c> until the first change. Setting the first
    /// nickname of a blog that had none is not a change.
    /// </summary>
    public DateTimeOffset? NicknameChangedAt { get; private set; }

    /// <summary>
    /// From when the owner may change the nickname again: <see cref="SubsiteRules.NicknameChangeInterval"/> after the last
    /// change; <c>null</c> when it was never changed.
    /// </summary>
    public DateTimeOffset? NicknameChangeableFrom => NicknameChangedAt + SubsiteRules.NicknameChangeInterval;

    /// <summary>Whether the owner may change the nickname at <paramref name="now"/> (ADR-0090: once in 30 days).</summary>
    public bool CanChangeNicknameAt(DateTimeOffset now) => NicknameChangeableFrom is not { } from || now >= from;

    /// <summary>
    /// The owner's change of the nickname (E04-05, ADR-0090) at <paramref name="now"/>. The first nickname of a blog that
    /// had none is free; any later change starts <see cref="SubsiteRules.NicknameChangeInterval"/> again and throws
    /// <see cref="InvalidOperationException"/> before it has passed. Whether the nickname is taken or reserved is checked
    /// by the caller. Returns the nickname the blog had before, or <c>null</c> when it had none or nothing changed.
    /// </summary>
    public string? ChangeNickname(string nickname, DateTimeOffset now)
    {
        var value = SubsiteRules.NormalizeNickname(nickname)
            ?? throw new ArgumentException("Not a nickname the platform accepts.", nameof(nickname));
        if (value == Nickname)
        {
            return null;
        }

        var former = Nickname;
        if (former is not null)
        {
            if (!CanChangeNicknameAt(now))
            {
                throw new InvalidOperationException($"The nickname may change again from {NicknameChangeableFrom:O}.");
            }

            NicknameChangedAt = now;
        }

        Nickname = value;
        return former;
    }

    /// <summary>
    /// The owner hid the profile (E04-10, ADR-0128): a guest sees only the name, the nickname and the avatar of the blog,
    /// not its description, cover, numbers, lists and tabs; search engines are asked not to index it. Signed-in readers
    /// see it whole. Only a personal blog is ever hidden.
    /// </summary>
    public bool HiddenProfile { get; private set; }

    /// <summary>
    /// «Показывать посты всем» (FR-PROFILE, ADR-0128): the posts of a hidden profile stay in the feeds and on their own
    /// pages for guests too. Off, a guest sees none of the owner's posts. Without a hidden profile it changes nothing.
    /// </summary>
    public bool ShowPostsToEveryone { get; private set; } = true;

    /// <summary>The posts of the owner are kept from guests: the profile is hidden and «показывать посты всем» is off.</summary>
    public bool PostsHiddenFromGuests => HiddenProfile && !ShowPostsToEveryone;

    /// <summary>Sets the privacy of a personal blog (ADR-0128). Throws for a topic: a topic is never hidden.</summary>
    public void SetPrivacy(bool hiddenProfile, bool showPostsToEveryone)
    {
        if (Type != SubsiteType.Personal)
        {
            throw new InvalidOperationException("Only a personal blog is hidden.");
        }

        HiddenProfile = hiddenProfile;
        ShowPostsToEveryone = showPostsToEveryone;
    }

    /// <summary>
    /// The owner asks search engines not to index the blog (spec.md §6, ADR-0228): its page and the posts in it are marked
    /// <c>noindex</c> and left out of the sitemap. Readers, the feeds and RSS are not affected. It survives
    /// <see cref="Erase"/>: the posts that stay keep it.
    /// </summary>
    public bool NoIndex { get; private set; }

    /// <summary>Sets <see cref="NoIndex"/>. Throws for a topic: in a topic every author chooses for their post.</summary>
    public void SetNoIndex(bool noIndex)
    {
        if (Type != SubsiteType.Personal)
        {
            throw new InvalidOperationException("Only a personal blog is closed to search engines.");
        }

        NoIndex = noIndex;
    }

    /// <summary>
    /// When the administration marked the personal blog as authentic (E16-09, ADR-0259): a free mark the readers see beside
    /// the name; <c>null</c> without it. Only an administrator puts and takes it, and both go into the moderators' journal.
    /// </summary>
    public DateTimeOffset? VerifiedAt { get; private set; }

    /// <summary>
    /// Puts the mark of authenticity at <paramref name="at"/> or takes it (<c>null</c>). Throws for a topic: the mark is a
    /// person's or an organisation's, and both write in a personal blog.
    /// </summary>
    public void SetVerified(DateTimeOffset? at)
    {
        if (Type != SubsiteType.Personal)
        {
            throw new InvalidOperationException("Only a personal blog is marked as authentic.");
        }

        VerifiedAt = at;
    }

    /// <summary>
    /// «Показывать, когда я онлайн» (E04-09, FR-PROFILE, ADR-0231): signed-in readers see on the blog's page that the owner
    /// is online. Off, nobody does, and the owner sees nobody's status either.
    /// </summary>
    public bool ShowOnline { get; private set; } = true;

    /// <summary>Sets <see cref="ShowOnline"/>. Throws for a topic: only a person is online.</summary>
    public void SetShowOnline(bool showOnline)
    {
        if (Type != SubsiteType.Personal)
        {
            throw new InvalidOperationException("Only a personal blog shows its owner online.");
        }

        ShowOnline = showOnline;
    }

    /// <summary>
    /// «Кто может комментировать по умолчанию» (E09-14, FR-PROFILE, ADR-0166): what a new post of the owner starts with.
    /// The posts already written keep their own choice (ADR-0150).
    /// </summary>
    public BlogCommentPolicy CommentDefault { get; private set; } = BlogCommentPolicy.Everyone;

    /// <summary>Sets <see cref="CommentDefault"/>. Throws for a topic: in a topic every author chooses for their post.</summary>
    public void SetCommentDefault(BlogCommentPolicy policy)
    {
        if (Type != SubsiteType.Personal)
        {
            throw new InvalidOperationException("Only a personal blog has a default for comments.");
        }

        if (!Enum.IsDefined(policy))
        {
            throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown comment policy.");
        }

        CommentDefault = policy;
    }

    /// <summary>
    /// When the owner of a personal blog finished or skipped the onboarding (E03-10, ADR-0102); <c>null</c> while it is
    /// still ahead. The blogs that existed before the onboarding have the time of their creation, so only new accounts see it.
    /// </summary>
    public DateTimeOffset? OnboardedAt { get; private set; }

    /// <summary>The owner of this personal blog has not been through the onboarding yet (ADR-0102).</summary>
    public bool OnboardingPending => Type == SubsiteType.Personal && OnboardedAt is null;

    /// <summary>
    /// Marks the onboarding as done at <paramref name="now"/>. Returns <c>false</c> and changes nothing when it was done
    /// already or the blog is a topic: the onboarding happens once (ADR-0102).
    /// </summary>
    public bool FinishOnboarding(DateTimeOffset now)
    {
        if (!OnboardingPending)
        {
            return false;
        }

        OnboardedAt = now;
        return true;
    }

    /// <summary>
    /// When the owner's account was frozen or asked to be deleted (E03-11, ADR-0180, <c>account.frozen</c>); <c>null</c>
    /// while it is shown. Nobody but the owner sees the profile of a frozen personal blog.
    /// </summary>
    public DateTimeOffset? FrozenAt { get; private set; }

    /// <summary>
    /// When the owner's account was erased (E03-11, ADR-0180, <c>account.deleted</c>): the profile is gone for good, and
    /// the posts the owner chose to keep are shown without an author.
    /// </summary>
    public DateTimeOffset? ErasedAt { get; private set; }

    /// <summary>
    /// When the account was last frozen or unfrozen: the events come by separate queues, so one older than this changes
    /// nothing (ADR-0180).
    /// </summary>
    public DateTimeOffset? FreezeChangedAt { get; private set; }

    /// <summary>Hides the personal blog while its account is frozen; a repeat or an older event changes nothing.</summary>
    public void Freeze(DateTimeOffset at)
    {
        if (FreezeChangedAt >= at)
        {
            return;
        }

        FrozenAt = at;
        FreezeChangedAt = at;
    }

    /// <summary>Shows the personal blog again, unless it was frozen after <paramref name="at"/>.</summary>
    public void Unfreeze(DateTimeOffset at)
    {
        if (FreezeChangedAt >= at)
        {
            return;
        }

        FrozenAt = null;
        FreezeChangedAt = at;
    }

    /// <summary>
    /// Erases the profile of a deleted account's personal blog (ADR-0180): name, description, nickname, avatar, cover,
    /// the onboarding mark and the privacy settings go; the row stays so the kept posts still have their blog.
    /// </summary>
    public void Erase(DateTimeOffset at)
    {
        ErasedAt ??= at;
        FrozenAt = null;
        Name = null;
        Description = null;
        Nickname = null;
        NicknameChangedAt = null;
        AvatarMediaId = null;
        CoverMediaId = null;
        CoverPosition = SubsiteRules.CoverPositionDefault;
        HiddenProfile = false;
        ShowPostsToEveryone = true;
        ShowOnline = true;
        VerifiedAt = null;
    }

    /// <summary>Whether others may not see the profile: the owner's account is frozen or erased.</summary>
    public bool IsClosed => FrozenAt is not null || ErasedAt is not null;
}

/// <summary>
/// A nickname a blog gave up (E04-05, ADR-0090). Its address leads to the blog's new one until another blog or topic takes
/// it; for <see cref="SubsiteRules.FormerNicknameHold"/> after <see cref="ReleasedAt"/> nobody else may.
/// </summary>
public sealed class FormerNickname
{
    /// <summary>The nickname in its stored form; one record per nickname.</summary>
    public required string Nickname { get; init; }

    /// <summary>The blog that had it.</summary>
    public Guid SubsiteId { get; init; }

    /// <summary>When the blog gave it up.</summary>
    public DateTimeOffset ReleasedAt { get; init; }

    /// <summary>Whether another blog may take it at <paramref name="now"/>.</summary>
    public bool IsFreeAt(DateTimeOffset now) => now >= ReleasedAt + SubsiteRules.FormerNicknameHold;
}

/// <summary>The rules of a blog's profile (FR-PROFILE).</summary>
public static partial class SubsiteRules
{
    /// <summary>The name: at most 25 characters (FR-PROFILE).</summary>
    public const int NameMaxLength = 25;

    /// <summary>The description: at most 160 characters (FR-PROFILE).</summary>
    public const int DescriptionMaxLength = 160;

    /// <summary>The cover position (ADR-0079): percent from the top edge of the picture, 0 to 100.</summary>
    public const int CoverPositionMax = 100;

    /// <summary>The middle of the picture: where a new cover starts.</summary>
    public const int CoverPositionDefault = 50;

    /// <summary>How often the owner may change the nickname (FR-PROFILE: not more than once in 30 days).</summary>
    public static readonly TimeSpan NicknameChangeInterval = TimeSpan.FromDays(30);

    /// <summary>
    /// How long a nickname a blog gave up stays its own (ADR-0090, a proposal awaiting the owner's confirmation): no
    /// other blog or topic may take it in that time.
    /// </summary>
    public static readonly TimeSpan FormerNicknameHold = TimeSpan.FromDays(90);

    public const int NicknameMinLength = 3;
    public const int NicknameMaxLength = 32;

    /// <summary>
    /// The length a person sees: text elements (grapheme clusters), so an emoji or a letter with a combining mark is
    /// one character, the way the client counts it.
    /// </summary>
    public static int LengthOf(string? text) => string.IsNullOrEmpty(text) ? 0 : new StringInfo(text).LengthInTextElements;

    public static bool IsValidName(string? name) => LengthOf(Clean(name)) <= NameMaxLength;

    /// <summary>
    /// The shortest name the onboarding takes (E03-10, FR-AUTH: «имя (2–30 символов)», ADR-0102). The longest is
    /// <see cref="NameMaxLength"/>: the onboarding sets the same name the blog settings edit.
    /// </summary>
    public const int OnboardingNameMinLength = 2;

    /// <summary>
    /// The name of the onboarding's first step (ADR-0102): from <see cref="OnboardingNameMinLength"/> to
    /// <see cref="NameMaxLength"/> characters, spaces at the ends not counted. An empty name is a skipped step, not this.
    /// </summary>
    public static bool IsValidOnboardingName(string? name) =>
        LengthOf(Clean(name)) is var length && length >= OnboardingNameMinLength && length <= NameMaxLength;

    public static bool IsValidDescription(string? description) => LengthOf(Clean(description)) <= DescriptionMaxLength;

    /// <summary>The rules of a topic (E11-12, ADR-0121): at most 2000 characters, room for a short list of points.</summary>
    public const int RulesMaxLength = 2000;

    public static bool IsValidRules(string? rules) => LengthOf(Clean(rules)) <= RulesMaxLength;

    public static bool IsValidCoverPosition(int position) => position is >= 0 and <= CoverPositionMax;

    /// <summary>
    /// The nickname in its stored form: trimmed, without a leading <c>@</c>, in lower case; Latin letters, digits and
    /// <c>_</c>, from <see cref="NicknameMinLength"/> to <see cref="NicknameMaxLength"/> characters, starting with a
    /// letter. <c>id</c> followed by digits only is the address of a blog without a nickname (<c>id123</c>), so it is
    /// never a nickname. <c>null</c> when <paramref name="nickname"/> is not one.
    /// </summary>
    public static string? NormalizeNickname(string? nickname)
    {
        var value = nickname?.Trim().TrimStart('@').ToLowerInvariant();
        return value is not null && NicknameForm().IsMatch(value) && !IdForm().IsMatch(value) ? value : null;
    }

    /// <summary>Trimmed text, or <c>null</c> when nothing is left.</summary>
    internal static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    [GeneratedRegex("^[a-z][a-z0-9_]{2,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex NicknameForm();

    [GeneratedRegex("^id[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex IdForm();
}
