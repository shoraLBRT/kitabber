namespace Platform.Modules.Moderation.Contracts;

/// <summary>
/// The kinds of a ban of an account (FR-MOD «бан на срок или навсегда, бан в мессенджере», E15-05, ADR-0171). The names
/// are those of the API and the journal and are never renamed.
/// </summary>
public static class RestrictionKinds
{
    /// <summary>The account only reads: it writes no posts, comments, reactions, subscriptions or messages.</summary>
    public const string General = "general";

    /// <summary>The account writes no private messages; everything else stays open to it.</summary>
    public const string Messages = "messages";

    /// <summary>Every kind, in the order of the admin panel.</summary>
    public static IReadOnlyList<string> All { get; } = [General, Messages];

    /// <summary>The kind as the journal writes it next to the sanctions of posts: <c>ban_general</c>, <c>ban_messages</c>.</summary>
    public static string JournalKind(string kind) => "ban_" + kind;
}

/// <summary>A ban that holds on an account (E15-05, ADR-0171).</summary>
/// <param name="Kind">One of <see cref="RestrictionKinds"/>.</param>
/// <param name="Until">When it ends by itself; <c>null</c> for a ban for good.</param>
/// <param name="Reason">The code of the reason (<see cref="SanctionReasons"/>).</param>
/// <param name="ReasonTitle">The name of the reason, shown to the account.</param>
/// <param name="Note">The moderator's words to the account; <c>null</c> without any.</param>
public sealed record AccountRestriction(string Kind, DateTimeOffset? Until, string Reason, string ReasonTitle, string? Note);

/// <summary>
/// What an account may not do now (E15-05, ADR-0171): the Moderation module answers it from its bans, and the API host
/// consults it before every write an endpoint marks (<c>RequiresUnrestrictedAccount</c> of Platform.Http). A ban past
/// its term no longer holds: the answer is computed against the clock, no job lifts it. The bans are cached for a short
/// time per account and dropped when a ban is put or lifted.
/// </summary>
public interface IAccountRestrictions
{
    /// <summary>The bans that hold on the account now, of every kind; empty for a free account.</summary>
    Task<IReadOnlyList<AccountRestriction>> HoldingAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>The ban that stops the account writing content (a general one); <c>null</c> when it is free to.</summary>
    Task<AccountRestriction?> ContentBlockedAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// The ban that stops the account writing private messages: a general ban or a messaging ban; <c>null</c> when it
    /// is free to.
    /// </summary>
    Task<AccountRestriction?> MessagesBlockedAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <summary>A moderator banned an account (E15-05, ADR-0171); the account is told with the reason and the term.</summary>
/// <param name="BanId">The ban.</param>
/// <param name="AccountId">The banned account, who is notified.</param>
/// <param name="Kind">One of <see cref="RestrictionKinds"/>.</param>
/// <param name="Until">When it ends; <c>null</c> for good.</param>
/// <param name="Reason">The name of the reason (<see cref="SanctionReason.Title"/>).</param>
/// <param name="Note">The moderator's words; <c>null</c> without any.</param>
/// <param name="OccurredAt">When the ban was put.</param>
/// <param name="Rule">The point of the rules (<see cref="SanctionReason.Rule"/>); <c>null</c> for «Другое».</param>
public sealed record AccountRestricted(
    Guid BanId,
    Guid AccountId,
    string Kind,
    DateTimeOffset? Until,
    string Reason,
    string? Note,
    DateTimeOffset OccurredAt,
    string? Rule = null);

/// <summary>A moderator lifted a ban of an account before its term (E15-05, ADR-0171); the account is told.</summary>
/// <param name="BanId">The ban lifted.</param>
/// <param name="AccountId">The account.</param>
/// <param name="Kind">One of <see cref="RestrictionKinds"/>.</param>
/// <param name="OccurredAt">When it was lifted.</param>
public sealed record AccountRestrictionLifted(Guid BanId, Guid AccountId, string Kind, DateTimeOffset OccurredAt);
