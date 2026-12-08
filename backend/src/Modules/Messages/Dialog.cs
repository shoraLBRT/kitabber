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

    /// <summary>
    /// Who wrote first: the new dialogs of a new account are counted by it (E13-09, ADR-0218). <c>null</c> for a dialog made
    /// before it was kept. The dialog outlives its messages, so deleting them gives no new dialogs.
    /// </summary>
    public Guid? StartedByAccountId { get; init; }

    /// <summary>When its latest message was sent: the order of the list of dialogs (E13-02, ADR-0202).</summary>
    public required DateTimeOffset LastMessageAt { get; set; }

    /// <summary>
    /// The first participant has read the messages sent up to this moment (E13-02, ADR-0202); <c>null</c> before they
    /// read any. A later message from the other side is unread for them.
    /// </summary>
    public DateTimeOffset? FirstReadUpTo { get; set; }

    /// <summary>The same for the second participant.</summary>
    public DateTimeOffset? SecondReadUpTo { get; set; }

    /// <summary>The two accounts in the order the dialog keeps them.</summary>
    public static (Guid First, Guid Second) Pair(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);

    public bool HasParticipant(Guid account) => FirstAccountId == account || SecondAccountId == account;

    /// <summary>Up to when <paramref name="account"/> has read the dialog; <c>null</c> before they read any.</summary>
    public DateTimeOffset? ReadUpToOf(Guid account) => FirstAccountId == account ? FirstReadUpTo : SecondReadUpTo;

    /// <summary>
    /// <paramref name="account"/> has read the messages sent up to <paramref name="at"/>; the mark never goes back.
    /// </summary>
    /// <returns>Whether the mark moved.</returns>
    public bool MarkRead(Guid account, DateTimeOffset at)
    {
        if (ReadUpToOf(account) is { } read && read >= at)
        {
            return false;
        }

        if (FirstAccountId == account)
        {
            FirstReadUpTo = at;
        }
        else
        {
            SecondReadUpTo = at;
        }

        return true;
    }

    /// <summary>The other participant of <paramref name="account"/>.</summary>
    public Guid PeerOf(Guid account) => FirstAccountId == account ? SecondAccountId : FirstAccountId;
}
