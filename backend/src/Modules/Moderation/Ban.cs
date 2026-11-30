namespace Platform.Modules.Moderation;

/// <summary>
/// A ban a moderator put on an account (E15-05, ADR-0171), of one of <see cref="Contracts.RestrictionKinds"/>. It holds
/// while it is not lifted and its term has not come (<see cref="HoldsAt"/>): a ban for a term ends by itself, no job
/// touches the row. An account has at most one ban of a kind that is not lifted (a unique index); a new ban of the same
/// kind replaces it, and lifting keeps the row with who lifted it and when.
/// </summary>
public sealed class Ban
{
    private Ban()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>The banned account.</summary>
    public Guid AccountId { get; private set; }

    /// <summary>One of <see cref="Contracts.RestrictionKinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>When the ban ends by itself; <c>null</c> for a ban for good.</summary>
    public DateTimeOffset? Until { get; private set; }

    /// <summary>The code of the reason (<see cref="Contracts.SanctionReasons"/>).</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>The moderator's words to the account; <c>null</c> without any.</summary>
    public string? Note { get; private set; }

    public Guid AppliedBy { get; private set; }

    public DateTimeOffset AppliedAt { get; private set; }

    public Guid? LiftedBy { get; private set; }

    public DateTimeOffset? LiftedAt { get; private set; }

    public static Ban Put(
        Guid account, string kind, DateTimeOffset? until, string reason, string? note, Guid by, DateTimeOffset at) =>
        new()
        {
            Id = Guid.CreateVersion7(at),
            AccountId = account,
            Kind = kind,
            Until = until,
            Reason = reason,
            Note = note,
            AppliedBy = by,
            AppliedAt = at,
        };

    /// <summary>Whether the ban holds at <paramref name="now"/>: not lifted and before its term.</summary>
    public bool HoldsAt(DateTimeOffset now) => LiftedAt is null && (Until is null || Until > now);

    public void Lift(Guid by, DateTimeOffset at)
    {
        LiftedBy ??= by;
        LiftedAt ??= at;
    }
}
