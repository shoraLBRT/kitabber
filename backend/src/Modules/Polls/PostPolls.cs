using Microsoft.EntityFrameworkCore;
using Platform.Modules.Polls.Contracts;

namespace Platform.Modules.Polls;

/// <summary>
/// The polls of a post for the Posts module (E05-16, ADR-0146): on every save of a post its poll blocks become its
/// polls. Only ids of this post's polls and of their options are kept; any other id the client sent is a new poll or
/// option, so a document cannot take over a poll of another post or forge an option of a poll.
/// </summary>
public sealed class PostPolls(PollsDbContext db, TimeProvider time) : IPostPolls
{
    public static readonly string TooManyPolls = $"A post has at most {PollLimits.MaxPollsPerPost} polls.";

    public const string PollLocked = "Someone has voted in this poll: it can only be removed, not changed.";

    public async Task<PollSaveResult> SaveAsync(
        Guid postId, Guid authorAccountId, IReadOnlyList<PollDraft> polls, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(polls);
        var errors = new Dictionary<int, string>();
        if (polls.Count > PollLimits.MaxPollsPerPost)
        {
            errors[PollLimits.MaxPollsPerPost] = TooManyPolls;
            return new PollSaveResult([], errors);
        }

        var stored = await db.Polls.Include(p => p.Options)
            .Where(p => p.PostId == postId)
            .ToListAsync(cancellationToken);
        var storedIds = stored.Select(p => p.Id).ToList();
        var voted = (await db.Ballots
            .Where(b => storedIds.Contains(b.PollId))
            .Select(b => b.PollId)
            .Distinct()
            .ToListAsync(cancellationToken)).ToHashSet();
        var now = time.GetUtcNow();
        var kept = new HashSet<Guid>();
        var saved = new List<SavedPoll>(polls.Count);
        for (var i = 0; i < polls.Count; i++)
        {
            var draft = polls[i];
            var poll = draft.Id is { } id && !kept.Contains(id) ? stored.Find(p => p.Id == id) : null;
            if (poll is null)
            {
                poll = new Poll
                {
                    Id = Guid.CreateVersion7(now),
                    PostId = postId,
                    AuthorAccountId = authorAccountId,
                    CreatedAt = now,
                };
                db.Polls.Add(poll);
            }

            kept.Add(poll.Id);
            if (voted.Contains(poll.Id))
            {
                // The votes were cast for these options (ADR-0146): the poll stays exactly as it was.
                if (!PollRules.IsUnchanged(poll, draft))
                {
                    errors[i] = PollLocked;
                }

                saved.Add(new SavedPoll(poll.Id, [.. poll.Options.OrderBy(o => o.Position).Select(o => o.Id)]));
                continue;
            }

            poll.Question = draft.Question;
            poll.Anonymous = draft.Anonymous;
            poll.Multiple = draft.Multiple;
            saved.Add(new SavedPoll(poll.Id, SaveOptions(poll, draft.Options, now)));
        }

        if (errors.Count > 0)
        {
            db.ChangeTracker.Clear();
            return new PollSaveResult([], errors);
        }

        // A poll no block names any longer goes, and its options and votes with it (the keys cascade).
        db.Polls.RemoveRange([.. stored.Where(p => !kept.Contains(p.Id))]);
        await db.SaveChangesAsync(cancellationToken);
        return new PollSaveResult(saved, errors);
    }

    // The options of a poll without votes become those of the draft: an option naming one of this poll's keeps its id.
    private List<Guid> SaveOptions(Poll poll, IReadOnlyList<PollOptionDraft> drafts, DateTimeOffset now)
    {
        var ids = new List<Guid>(drafts.Count);
        for (var j = 0; j < drafts.Count; j++)
        {
            var draft = drafts[j];
            var option = draft.Id is { } id && !ids.Contains(id) ? poll.Options.Find(o => o.Id == id) : null;
            if (option is null)
            {
                option = new PollOption { Id = Guid.CreateVersion7(now), PollId = poll.Id };
                db.PollOptions.Add(option);
            }

            option.Position = j;
            option.Text = draft.Text;
            ids.Add(option.Id);
        }

        db.PollOptions.RemoveRange([.. poll.Options.Where(o => !ids.Contains(o.Id))]);
        return ids;
    }
}
