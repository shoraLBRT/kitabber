namespace Platform.Modules.Polls.Contracts;

/// <summary>The limits of polls in a post (ADR-0146).</summary>
public static class PollLimits
{
    /// <summary>The most poll blocks one post may have: a post is a text to read, not a questionnaire.</summary>
    public const int MaxPollsPerPost = 5;
}

/// <summary>An option of a poll block as the author saved it.</summary>
/// <param name="Id">The id the server gave the option earlier, as the block names it; <c>null</c> for a new one.</param>
/// <param name="Text">What the option says.</param>
public sealed record PollOptionDraft(Guid? Id, string Text);

/// <summary>A poll block of a post as the author saved it, in the order of the document (ADR-0146).</summary>
/// <param name="Id">The id the server gave the poll earlier, as the block names it; <c>null</c> for a new one.</param>
/// <param name="Question">What the poll asks.</param>
/// <param name="Options">Its options in the order the reader sees.</param>
/// <param name="Anonymous">Whether no one, the author included, may see who voted for what.</param>
/// <param name="Multiple">Whether a voter may pick more than one option.</param>
public sealed record PollDraft(Guid? Id, string Question, IReadOnlyList<PollOptionDraft> Options, bool Anonymous, bool Multiple);

/// <summary>The ids the server keeps for a saved poll block: of the poll, and of its options in the same order.</summary>
public sealed record SavedPoll(Guid Id, IReadOnlyList<Guid> OptionIds);

/// <summary>The outcome of <see cref="IPostPolls.SaveAsync"/>.</summary>
/// <param name="Polls">The ids of every poll in the order given; empty when there are errors.</param>
/// <param name="Errors">What is wrong with a poll, by its place in the list given; empty when they are saved.</param>
public sealed record PollSaveResult(IReadOnlyList<SavedPoll> Polls, IReadOnlyDictionary<int, string> Errors)
{
    public bool IsSaved => Errors.Count == 0;
}

/// <summary>
/// The polls of a post (E05-16, ADR-0146). The Polls module keeps every poll and its votes; the Posts module tells it,
/// on every save of a post, which poll blocks the post has now. The ids in the stored document are always the ones this
/// gives back, never the ones the client sent.
/// </summary>
public interface IPostPolls
{
    /// <summary>
    /// Makes <paramref name="polls"/> the polls of the post <paramref name="postId"/> by <paramref name="authorAccountId"/>.
    /// A block naming a poll of this post keeps it, and an option naming one of its options keeps that; any other id is
    /// a new poll or option. A poll someone has voted in stays as it is: a change to its question, options or settings
    /// is an error. A poll of the post no block names any longer is removed with its votes.
    /// </summary>
    Task<PollSaveResult> SaveAsync(
        Guid postId, Guid authorAccountId, IReadOnlyList<PollDraft> polls, CancellationToken cancellationToken);
}
