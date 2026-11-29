namespace Platform.Modules.Polls;

/// <summary>
/// The poll of one «Опрос» block of a post (E05-16, ADR-0146): its question, options and settings as the author last
/// saved them. The post and the author are known only by their identifiers (FR-ID-1). Once someone has voted, the poll
/// stays as it is; the author may only remove the block, and the votes go with it.
/// </summary>
public sealed class Poll
{
    public Guid Id { get; init; }

    /// <summary>The post whose document holds the block.</summary>
    public Guid PostId { get; init; }

    /// <summary>The post's author: they see the results without voting.</summary>
    public Guid AuthorAccountId { get; init; }

    public string Question { get; set; } = string.Empty;

    /// <summary>No one, the author included, may see who voted for what; the counts stay open to voters.</summary>
    public bool Anonymous { get; set; }

    /// <summary>A voter may pick more than one option.</summary>
    public bool Multiple { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The options in the order the reader sees (<see cref="PollOption.Position"/>).</summary>
    public List<PollOption> Options { get; init; } = [];
}

/// <summary>One option of a <see cref="Poll"/>.</summary>
public sealed class PollOption
{
    public Guid Id { get; init; }

    public Guid PollId { get; init; }

    /// <summary>Its place among the options, from 0.</summary>
    public int Position { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// One account's vote in a poll (ADR-0146): one per poll and account, which the key of the table enforces, so a second
/// vote can only replace the first. Its <see cref="Choices"/> are the options picked: one, or several in a poll with
/// <see cref="Poll.Multiple"/>.
/// </summary>
public sealed class Ballot
{
    public Guid PollId { get; init; }

    public Guid AccountId { get; init; }

    /// <summary>When the vote was last cast or changed: the list of voters shows the newest first.</summary>
    public DateTimeOffset VotedAt { get; set; }

    public List<BallotChoice> Choices { get; init; } = [];
}

/// <summary>An option a <see cref="Ballot"/> picks.</summary>
public sealed class BallotChoice
{
    public Guid PollId { get; init; }

    public Guid AccountId { get; init; }

    public Guid OptionId { get; init; }

    /// <summary>The moment of its ballot, kept here so the voters of one option are paged by one index.</summary>
    public DateTimeOffset VotedAt { get; init; }
}
