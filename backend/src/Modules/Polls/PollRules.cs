using Platform.Modules.Polls.Contracts;

namespace Platform.Modules.Polls;

/// <summary>The count of one option: how many voters picked it and what share of all voters that is.</summary>
/// <param name="Id">The option.</param>
/// <param name="Votes">How many voters picked it.</param>
/// <param name="Percent">Their share of all voters, rounded to a whole percent; in a multiple-choice poll the shares
/// add up to more than 100.</param>
public sealed record PollOptionResult(Guid Id, int Votes, int Percent);

/// <summary>The results of a poll: how many people voted, and the count of every option in the reader's order.</summary>
public sealed record PollResults(int Voters, IReadOnlyList<PollOptionResult> Options);

/// <summary>The rules of polls and votes (E05-16, ADR-0146), apart from the database so they are tested on their own.</summary>
public static class PollRules
{
    /// <summary>
    /// Whether <paramref name="draft"/> describes <paramref name="poll"/> exactly: the same question, settings, and
    /// options by id and text in the same order. A poll with votes may only be saved unchanged.
    /// </summary>
    public static bool IsUnchanged(Poll poll, PollDraft draft)
    {
        ArgumentNullException.ThrowIfNull(poll);
        ArgumentNullException.ThrowIfNull(draft);
        var options = poll.Options.OrderBy(o => o.Position).ToList();
        return poll.Question == draft.Question
            && poll.Anonymous == draft.Anonymous
            && poll.Multiple == draft.Multiple
            && options.Count == draft.Options.Count
            && options.Zip(draft.Options).All(pair => pair.First.Id == pair.Second.Id && pair.First.Text == pair.Second.Text);
    }

    /// <summary>
    /// What is wrong with a vote for <paramref name="picked"/> in <paramref name="poll"/>, or <c>null</c> when it may be
    /// cast: at least one option, each of this poll and named once, and only one unless the poll is multiple-choice.
    /// </summary>
    public static string? VoteProblem(Poll poll, IReadOnlyCollection<Guid>? picked)
    {
        ArgumentNullException.ThrowIfNull(poll);
        if (picked is null || picked.Count == 0)
        {
            return "Pick at least one option.";
        }

        if (picked.Distinct().Count() != picked.Count)
        {
            return "Each option is picked once.";
        }

        if (picked.Any(id => poll.Options.All(o => o.Id != id)))
        {
            return "Every option must be one of this poll.";
        }

        return picked.Count > 1 && !poll.Multiple ? "This poll takes one option." : null;
    }

    /// <summary>
    /// Whether the account <paramref name="account"/> sees the results (ADR-0146): a voter does, and the post's author
    /// does without voting; a guest and a reader who has not voted see only the options, so the counts do not sway the
    /// vote.
    /// </summary>
    public static bool MaySeeResults(Poll poll, Guid? account, bool hasVoted)
    {
        ArgumentNullException.ThrowIfNull(poll);
        return account is not null && (hasVoted || account == poll.AuthorAccountId);
    }

    /// <summary>The results from <paramref name="voters"/> and the votes of every option in <paramref name="counts"/>.</summary>
    public static PollResults Results(Poll poll, int voters, IReadOnlyDictionary<Guid, int> counts)
    {
        ArgumentNullException.ThrowIfNull(poll);
        ArgumentNullException.ThrowIfNull(counts);
        return new PollResults(
            voters,
            [
                .. poll.Options.OrderBy(o => o.Position).Select(o =>
                {
                    var votes = counts.GetValueOrDefault(o.Id);
                    return new PollOptionResult(o.Id, votes, Percent(votes, voters));
                }),
            ]);
    }

    /// <summary><paramref name="votes"/> of <paramref name="voters"/> as a whole percent, halves away from zero; 0 with no voters.</summary>
    public static int Percent(int votes, int voters) =>
        voters <= 0 ? 0 : (int)Math.Round(votes * 100m / voters, MidpointRounding.AwayFromZero);
}
