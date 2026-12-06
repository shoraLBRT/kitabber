namespace Platform.Modules.Messages;

/// <summary>
/// A private dialog of two accounts (E13-01, ADR-0201). There is at most one per pair: it is made by the first message
/// either of them sends the other, and only these two read it. The pair is kept in one order, the smaller id first
/// (<see cref="Pair"/>), so a unique index finds it whoever writes first.
/// </summary>
public sealed class Dialog
{
    public required Guid Id { get; init; }

    /// <summary>The participant with the smaller id.</summary>
    public required Guid FirstAccountId { get; init; }

    /// <summary>The participant with the larger id.</summary>
    public required Guid SecondAccountId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When its latest message was sent: the order of the list of dialogs (#191).</summary>
    public required DateTimeOffset LastMessageAt { get; set; }

    /// <summary>The two accounts in the order the dialog keeps them.</summary>
    public static (Guid First, Guid Second) Pair(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);

    public bool HasParticipant(Guid account) => FirstAccountId == account || SecondAccountId == account;

    /// <summary>The other participant of <paramref name="account"/>.</summary>
    public Guid PeerOf(Guid account) => FirstAccountId == account ? SecondAccountId : FirstAccountId;
}
