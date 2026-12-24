namespace Platform.Modules.Moderation;

/// <summary>
/// A sanction a moderator put on a post (E15-04, ADR-0169), one of <see cref="Contracts.SanctionKinds.Reversible"/>, or on
/// a comment (E15-04b, ADR-0225), one of <see cref="Contracts.SanctionKinds.OfComments"/>.
/// It holds while <see cref="LiftedAt"/> is <c>null</c>; a post has at most one sanction of a kind that holds (a
/// unique index), and lifting keeps the row with who lifted it and when.
/// </summary>
public sealed class Sanction
{
    private Sanction()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>The post the sanction is on, or the post of the comment it is on.</summary>
    public Guid PostId { get; private set; }

    /// <summary>The comment the sanction is on (E15-04b, ADR-0225); <c>null</c> for a sanction of a post.</summary>
    public Guid? CommentId { get; private set; }

    /// <summary>
    /// Whether the staff of the post's topic put it on a comment by their right (ADR-0186, ADR-0225): they lift only such
    /// ones; <c>false</c> for one a moderator of the platform put and for a sanction of a post.
    /// </summary>
    public bool ByTopicStaff { get; private set; }

    /// <summary>The author of the post or the comment, who is told; empty for a guest comment.</summary>
    public Guid AuthorAccountId { get; private set; }

    /// <summary>One of <see cref="Contracts.SanctionKinds.Reversible"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The code of the reason (<see cref="Contracts.SanctionReasons"/>).</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>The moderator's words to the author; <c>null</c> without any.</summary>
    public string? Note { get; private set; }

    /// <summary>
    /// The topic the post was removed from, for <see cref="Contracts.SanctionKinds.TopicRemoval"/>; for a sanction of a
    /// comment, the topic its post was in.
    /// </summary>
    public Guid? FromBlogId { get; private set; }

    /// <summary>
    /// Who asked for a <see cref="Contracts.SanctionKinds.LegalBlock"/> (E15-07, ADR-0191): an authority or a court;
    /// <c>null</c> for every other kind.
    /// </summary>
    public string? Authority { get; private set; }

    /// <summary>The document of the request (its number, date, address) for a legal block; <c>null</c> for the rest.</summary>
    public string? Document { get; private set; }

    public Guid AppliedBy { get; private set; }

    public DateTimeOffset AppliedAt { get; private set; }

    public Guid? LiftedBy { get; private set; }

    public DateTimeOffset? LiftedAt { get; private set; }

    public bool Holds => LiftedAt is null;

    public static Sanction Put(
        Guid postId,
        Guid author,
        string kind,
        string reason,
        string? note,
        Guid? fromBlogId,
        Guid by,
        DateTimeOffset at,
        LegalGround? ground = null) =>
        new()
        {
            Id = Guid.CreateVersion7(at),
            PostId = postId,
            AuthorAccountId = author,
            Kind = kind,
            Reason = reason,
            Note = note,
            FromBlogId = fromBlogId,
            Authority = ground?.Authority,
            Document = ground?.Document,
            AppliedBy = by,
            AppliedAt = at,
        };

    /// <summary>A sanction of a comment (E15-04b, ADR-0225).</summary>
    public static Sanction PutOnComment(
        Guid commentId,
        Guid postId,
        Guid author,
        string kind,
        string reason,
        string? note,
        Guid? topicId,
        bool byTopicStaff,
        Guid by,
        DateTimeOffset at)
    {
        var sanction = Put(postId, author, kind, reason, note, topicId, by, at);
        sanction.CommentId = commentId;
        sanction.ByTopicStaff = byTopicStaff;
        return sanction;
    }

    public void Lift(Guid by, DateTimeOffset at)
    {
        LiftedBy ??= by;
        LiftedAt ??= at;
    }
}

/// <summary>
/// The ground of a block on a request of an authority (E15-07, ADR-0191): who asked and the document they sent.
/// </summary>
/// <param name="Authority">Who asked: an authority or a court.</param>
/// <param name="Document">The document: its number, date or address.</param>
public sealed record LegalGround(string Authority, string Document);

/// <summary>What a line of the journal records.</summary>
public enum JournalAction
{
    /// <summary>A sanction was put.</summary>
    Applied = 1,

    /// <summary>A sanction was lifted.</summary>
    Lifted = 2,

    /// <summary>An item of the review queue was approved (E15-08, ADR-0172); an appeal granted (ADR-0192).</summary>
    Approved = 3,

    /// <summary>An item of the review queue was rejected (E15-08, ADR-0172); an appeal refused (ADR-0192).</summary>
    Rejected = 4,

    /// <summary>An item of the review queue was hidden (#162, ADR-0177).</summary>
    Hidden = 5,
}

/// <summary>
/// A line of the journal of the moderators' actions (E15-04, ADR-0169): who did what to which post, when and why. The
/// journal only grows: the application has no path to change a line and the database refuses an <c>UPDATE</c>. It
/// keeps only identifiers, no names, so a deleted account leaves nothing personal in it.
/// </summary>
public sealed class JournalEntry
{
    private JournalEntry()
    {
    }

    /// <summary>The number of the line, in the order of writing.</summary>
    public long Id { get; private set; }

    public DateTimeOffset At { get; private set; }

    /// <summary>The moderator or admin who acted.</summary>
    public Guid ActorAccountId { get; private set; }

    public JournalAction Action { get; private set; }

    /// <summary>
    /// One of <see cref="Contracts.SanctionKinds"/>, a ban of an account (<see cref="Contracts.RestrictionKinds.JournalKind"/>)
    /// or a decision of the review queue (<see cref="ReviewKind"/>).
    /// </summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The post; <c>null</c> for a ban of an account.</summary>
    public Guid? PostId { get; private set; }

    /// <summary>The comment of a sanction of a comment and of its appeal (ADR-0225); <c>null</c> for everything else.</summary>
    public Guid? CommentId { get; private set; }

    /// <summary>The post's author, or the banned account.</summary>
    public Guid AuthorAccountId { get; private set; }

    /// <summary>The term of a ban put; <c>null</c> for a ban for good and for everything else.</summary>
    public DateTimeOffset? Until { get; private set; }

    /// <summary>The topic of an administrator's action on a topic (E15-12, ADR-0176); <c>null</c> for everything else.</summary>
    public Guid? TopicId { get; private set; }

    /// <summary>The code of the reason; <c>null</c> for a lift.</summary>
    public string? Reason { get; private set; }

    public string? Note { get; private set; }

    /// <summary>Who asked for a legal block put (E15-07, ADR-0191); <c>null</c> for everything else.</summary>
    public string? Authority { get; private set; }

    /// <summary>The document of the request of a legal block put (ADR-0191); <c>null</c> for everything else.</summary>
    public string? Document { get; private set; }

    /// <summary>
    /// The sanction put or lifted, the ban, or the item of the review queue; for a merge of topics, the topic that took
    /// the merged one (ADR-0176); <c>null</c> for a purge, which leaves no sanction, and the other actions on topics.
    /// </summary>
    public Guid? SanctionId { get; private set; }

    public static JournalEntry Of(Sanction sanction, JournalAction action, Guid actor, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(sanction);
        return new()
        {
            At = at,
            ActorAccountId = actor,
            Action = action,
            Kind = sanction.Kind,
            PostId = sanction.PostId,
            CommentId = sanction.CommentId,
            AuthorAccountId = sanction.AuthorAccountId,
            Reason = action == JournalAction.Applied ? sanction.Reason : null,
            Note = action == JournalAction.Applied ? sanction.Note : null,
            // The ground of a legal block (ADR-0191) is the point of its line: who asked and by which document.
            Authority = action == JournalAction.Applied ? sanction.Authority : null,
            Document = action == JournalAction.Applied ? sanction.Document : null,
            // The topic a post was removed from (ADR-0186), so the topic's journal shows the removal and its lift.
            TopicId = sanction.FromBlogId,
            SanctionId = sanction.Id,
        };
    }

    /// <summary>The kind of a post pinned at the top of a topic or unpinned by a topic moderator (E11-09, ADR-0186).</summary>
    public const string TopicPinKind = "topic_pin";

    /// <summary>
    /// The line of a post pinned in its topic (<see cref="JournalAction.Applied"/>) or unpinned
    /// (<see cref="JournalAction.Lifted"/>) by a moderator of the topic or of the platform (E11-09, ADR-0186).
    /// </summary>
    public static JournalEntry OfTopicPin(
        Guid postId, Guid author, Guid topicId, bool pinned, Guid actor, DateTimeOffset at) =>
        new()
        {
            At = at,
            ActorAccountId = actor,
            Action = pinned ? JournalAction.Applied : JournalAction.Lifted,
            Kind = TopicPinKind,
            PostId = postId,
            AuthorAccountId = author,
            TopicId = topicId,
        };

    /// <summary>The kind of a post marked a material of the platform or unmarked by the editorial staff (ADR-0194).</summary>
    public const string EditorialKind = "editorial";

    /// <summary>The kind of a post pinned on the main feeds or unpinned by the editorial staff (ADR-0194).</summary>
    public const string HomePinKind = "home_pin";

    /// <summary>
    /// The line of an editorial action (E07-14, ADR-0194): <see cref="EditorialKind"/> or <see cref="HomePinKind"/>,
    /// <see cref="JournalAction.Applied"/> when the mark or the pin is put, <see cref="JournalAction.Lifted"/> when taken.
    /// </summary>
    public static JournalEntry OfEditorial(
        string kind, Guid postId, Guid author, bool on, Guid actor, DateTimeOffset at) =>
        new()
        {
            At = at,
            ActorAccountId = actor,
            Action = on ? JournalAction.Applied : JournalAction.Lifted,
            Kind = kind,
            PostId = postId,
            AuthorAccountId = author,
        };

    /// <summary>The kind of a moderation warning put over a post, changed or taken off (E15-06, ADR-0198).</summary>
    public const string WarningKind = "warning";

    /// <summary>
    /// The line of a moderation warning (E15-06, ADR-0198): <see cref="JournalAction.Applied"/> with its text in the note
    /// when it is put or its text changed, <see cref="JournalAction.Lifted"/> when taken off.
    /// </summary>
    public static JournalEntry OfWarning(Guid postId, Guid author, string? warning, Guid actor, DateTimeOffset at) =>
        new()
        {
            At = at,
            ActorAccountId = actor,
            Action = warning is null ? JournalAction.Lifted : JournalAction.Applied,
            Kind = WarningKind,
            PostId = postId,
            AuthorAccountId = author,
            Note = warning,
        };

    /// <summary>The line of a ban put or lifted (E15-05, ADR-0171); the sanction id is the ban's.</summary>
    public static JournalEntry Of(Ban ban, JournalAction action, Guid actor, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(ban);
        var applied = action == JournalAction.Applied;
        return new()
        {
            At = at,
            ActorAccountId = actor,
            Action = action,
            Kind = Contracts.RestrictionKinds.JournalKind(ban.Kind),
            AuthorAccountId = ban.AccountId,
            Reason = applied ? ban.Reason : null,
            Note = applied ? ban.Note : null,
            Until = applied ? ban.Until : null,
            SanctionId = ban.Id,
        };
    }

    /// <summary>The kind a decision of the review queue is journaled as: <c>review_post</c> or <c>review_comment</c>.</summary>
    public static string ReviewKind(string contentKind) => "review_" + contentKind;

    /// <summary>The line of a decision of the review queue (E15-08, ADR-0172); the sanction id is the item's.</summary>
    public static JournalEntry OfReview(ReviewItem item, JournalAction action, Guid actor, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new()
        {
            At = at,
            ActorAccountId = actor,
            Action = action,
            Kind = ReviewKind(item.ContentKind),
            // An image (E15-19, ADR-0187) belongs to no post; its rejection is for explicit content, not spam.
            PostId = item.PostId == Guid.Empty ? null : item.PostId,
            AuthorAccountId = item.AuthorAccountId,
            Reason = action is JournalAction.Rejected or JournalAction.Hidden
                ? AntispamReview.ReasonOf(item.ContentKind)
                : null,
            SanctionId = item.Id,
        };
    }

    /// <summary>
    /// The line of an administrator's action on a topic (E15-12, ADR-0176): the kind is the action, the author is the
    /// topic's owner (an empty id for a topic without one), the note says what changed; for a merge the sanction id is
    /// the topic that took the merged one.
    /// </summary>
    public static JournalEntry OfTopic(Blogs.Contracts.TopicAdministered action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new()
        {
            At = action.OccurredAt,
            ActorAccountId = action.ActorAccountId,
            Action = JournalAction.Applied,
            Kind = action.Action,
            AuthorAccountId = action.OwnerAccountId ?? Guid.Empty,
            Note = action.Note is { Length: > ModerationDbContext.NoteMaxLength } note
                ? note[..ModerationDbContext.NoteMaxLength]
                : action.Note,
            TopicId = action.TopicId,
            SanctionId = action.IntoTopicId,
        };
    }

    /// <summary>
    /// The line of a mark of authenticity put (<see cref="JournalAction.Applied"/>) or taken
    /// (<see cref="JournalAction.Lifted"/>) by an administrator (E16-09, ADR-0259): the author is the blog's owner, the note
    /// the administrator's grounds.
    /// </summary>
    public static JournalEntry OfBlogVerification(Blogs.Contracts.BlogVerificationChanged change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return new()
        {
            At = change.OccurredAt,
            ActorAccountId = change.ActorAccountId,
            Action = change.Verified ? JournalAction.Applied : JournalAction.Lifted,
            Kind = Blogs.Contracts.BlogVerificationChanged.JournalKind,
            AuthorAccountId = change.OwnerAccountId,
            Note = change.Note is { Length: > ModerationDbContext.NoteMaxLength } note
                ? note[..ModerationDbContext.NoteMaxLength]
                : change.Note,
        };
    }

    /// <summary>The kind of a thread of comments the post's author deleted under their post (E09-13, ADR-0184).</summary>
    public const string CommentThreadKind = "comment_thread_delete";

    /// <summary>
    /// The line of a thread of comments the post's author deleted under their post (E09-13, ADR-0184): the actor and the
    /// author are the post's author, the sanction id is the comment whose thread went, the note how many comments went.
    /// </summary>
    public static JournalEntry OfCommentThread(Comments.Contracts.CommentThreadDeleted deleted)
    {
        ArgumentNullException.ThrowIfNull(deleted);
        return new()
        {
            At = deleted.OccurredAt,
            ActorAccountId = deleted.PostAuthorAccountId,
            Action = JournalAction.Applied,
            Kind = CommentThreadKind,
            PostId = deleted.PostId,
            AuthorAccountId = deleted.PostAuthorAccountId,
            Note = $"комментариев: {deleted.Count}",
            SanctionId = deleted.CommentId,
        };
    }

    /// <summary>The kind of a guest comment erased by a moderator on its author's request (E19-18, ADR-0256).</summary>
    public const string GuestErasureKind = "guest_comment_erasure";

    /// <summary>
    /// The line of a guest comment erased on its author's request (E19-18, ADR-0256). A guest has no account: the author
    /// is an empty one, as in a sanction of a guest comment; the note says where the request came from.
    /// </summary>
    public static JournalEntry OfGuestErasure(Guid commentId, Guid postId, string? note, Guid actor, DateTimeOffset at) =>
        new()
        {
            At = at,
            ActorAccountId = actor,
            Action = JournalAction.Applied,
            Kind = GuestErasureKind,
            PostId = postId,
            CommentId = commentId,
            AuthorAccountId = Guid.Empty,
            Note = note,
        };

    /// <summary>The kind of an entry added to or removed from a list of the antispam (E15-23, ADR-0179).</summary>
    public const string SpamListEntryKind = "antispam_entry";

    /// <summary>The kind of a change of the action of a list of the antispam (E15-23, ADR-0179).</summary>
    public const string SpamListActionKind = "antispam_action";

    /// <summary>
    /// The line of an administrator's edit of a list of the antispam or of the vocabulary filter (E15-23, ADR-0179): an
    /// entry added (<see cref="JournalAction.Applied"/>) or removed (<see cref="JournalAction.Lifted"/>), or the list's
    /// action set. The reason is the list, the note the entry's value or the new action, the sanction id the entry; the
    /// author is empty, as for a topic without an owner.
    /// </summary>
    public static JournalEntry OfSpamList(
        string kind, JournalAction action, string list, string note, Guid? entryId, Guid actor, DateTimeOffset at) =>
        new()
        {
            At = at,
            ActorAccountId = actor,
            Action = action,
            Kind = kind,
            AuthorAccountId = Guid.Empty,
            Reason = list,
            Note = note,
            SanctionId = entryId,
        };

    /// <summary>The kind of an administrator's edit of an entry of a directory (E15-13, ADR-0189).</summary>
    public const string DictionaryEntryKind = "dictionary_entry";

    /// <summary>The directory of reactions, as the reason of <see cref="DictionaryEntryKind"/> names it.</summary>
    public const string ReactionsDictionary = "reactions";

    /// <summary>The rules of the achievements, as the reason of <see cref="DictionaryEntryKind"/> names them (ADR-0260).</summary>
    public const string AchievementsDictionary = "achievements";

    /// <summary>The stop list of topic names, as the reason of <see cref="DictionaryEntryKind"/> names it (ADR-0176).</summary>
    public const string TopicStopWordsDictionary = "topic_stop_words";

    /// <summary>
    /// The line of an administrator's edit of the directory of reactions (E15-13, ADR-0189): the reason is the
    /// directory, the note the code of the entry and what changed; the author is empty, as for a list of the antispam.
    /// </summary>
    public static JournalEntry OfReactionSet(Reactions.Contracts.ReactionSetEdited edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        return OfDictionary(ReactionsDictionary, edited.Code, edited.Note, edited.ActorAccountId, edited.OccurredAt);
    }

    /// <summary>The line of an administrator's edit of a rule of the achievements (E16-14b, ADR-0260), in the same form.</summary>
    public static JournalEntry OfAchievementRule(Achievements.Contracts.AchievementRuleEdited edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        return OfDictionary(AchievementsDictionary, edited.Key, edited.Note, edited.ActorAccountId, edited.OccurredAt);
    }

    /// <summary>The line of an administrator's edit of the stop list of topic names (E15-12b, ADR-0176), in the same form.</summary>
    public static JournalEntry OfTopicStopWord(Blogs.Contracts.TopicStopWordEdited edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        return OfDictionary(TopicStopWordsDictionary, edited.Word, edited.Note, edited.ActorAccountId, edited.OccurredAt);
    }

    private static JournalEntry OfDictionary(string dictionary, string entry, string change, Guid actor, DateTimeOffset at)
    {
        var note = $"{entry}: {change}";
        return new()
        {
            At = at,
            ActorAccountId = actor,
            Action = JournalAction.Applied,
            Kind = DictionaryEntryKind,
            AuthorAccountId = Guid.Empty,
            Reason = dictionary,
            Note = note.Length > ModerationDbContext.NoteMaxLength ? note[..ModerationDbContext.NoteMaxLength] : note,
        };
    }

    /// <summary>
    /// The line of a decided appeal (E15-21, ADR-0192): the actor is the deciding moderator, the action approved for an
    /// overturned decision and rejected for one upheld, the kind <see cref="Appeals.JournalKind"/>, the reason that of the
    /// sanction or the ban, the note the moderator's answer, the sanction id the sanction or the ban appealed.
    /// </summary>
    public static JournalEntry OfAppeal(Appeal appeal)
    {
        ArgumentNullException.ThrowIfNull(appeal);
        return new()
        {
            At = appeal.DecidedAt!.Value,
            ActorAccountId = appeal.DecidedBy!.Value,
            Action = appeal.Outcome == Contracts.AppealOutcomes.Overturned ? JournalAction.Approved : JournalAction.Rejected,
            Kind = Appeals.JournalKind,
            PostId = appeal.PostId,
            CommentId = appeal.CommentId,
            AuthorAccountId = appeal.AuthorAccountId,
            Reason = appeal.Reason,
            Note = appeal.Answer,
            SanctionId = appeal.SubjectId,
        };
    }

    public static JournalEntry OfPurge(
        Guid postId, Guid author, string reason, string? note, Guid actor, DateTimeOffset at) =>
        new()
        {
            At = at,
            ActorAccountId = actor,
            Action = JournalAction.Applied,
            Kind = Contracts.SanctionKinds.Purge,
            PostId = postId,
            AuthorAccountId = author,
            Reason = reason,
            Note = note,
        };
}
