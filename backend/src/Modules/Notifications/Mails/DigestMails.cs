using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Notifications.Mails;

/// <summary>
/// The weekly digest (E12-07, FR-NOTIFY, ADR-0213): the best posts of the week a person did not open, for those who turned
/// it on. The schedule is <see cref="NotificationMailRules.DigestDue"/>; each account is marked with the digest's moment in
/// the transaction of its letter, so neither a second instance nor a restart sends it again.
/// </summary>
public sealed class DigestMails(
    NotificationsDbContext db,
    NotificationLetters letters,
    IAccountMail accounts,
    IPostDigest digest,
    IBlogNames blogs,
    TimeProvider time)
{
    public const string Template = "digest";

    /// <summary>The accounts that did not have the digest due now yet; empty when none is due.</summary>
    public async Task<List<Guid>> DueAsync(int limit, CancellationToken ct) =>
        NotificationMailRules.DigestDue(time.GetUtcNow()) is { } moment
            ? await Waiting(moment).OrderBy(a => a).Take(limit).ToListAsync(ct)
            : [];

    /// <summary>Writes the digest to <paramref name="account"/>; <c>false</c> when there is nothing to write.</summary>
    public async Task<bool> SendAsync(Guid account, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (NotificationMailRules.DigestDue(time.GetUtcNow()) is not { } moment
            || !await letters.TryLockAsync(account, ct)
            || !await Waiting(moment).ContainsAsync(account, ct))
        {
            return false;
        }

        IReadOnlyList<DigestPost> posts = (await accounts.ReachableAsync([account], ct)).Contains(account)
            ? await digest.ChooseAsync(
                account, moment - NotificationMailRules.DigestPeriod, moment, NotificationMailRules.DigestMaxPosts, ct)
            : [];
        var sent = posts.Count >= NotificationMailRules.DigestMinPosts;
        if (sent)
        {
            await WriteAsync(account, posts, ct);
        }

        // Marked without a letter too: an account with nothing to send is not looked at again this week.
        (await letters.StateAsync(account, ct)).LastDigestAt = moment;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return sent;
    }

    // Who turned the digest on after its moment gets the next one.
    private IQueryable<Guid> Waiting(DateTimeOffset moment) =>
        db.Choices.AsNoTracking()
            .Where(c => c.Event == NotificationEvent.Digest && c.Channel == NotificationChannel.Mail
                && c.Enabled && c.UpdatedAt <= moment
                && !db.MailStates.Any(s => s.AccountId == c.AccountId && s.LastDigestAt >= moment))
            .Select(c => c.AccountId);

    private async Task WriteAsync(Guid account, IReadOnlyList<DigestPost> posts, CancellationToken ct)
    {
        var names = await blogs.FindAsync(
            [.. posts.Select(p => p.BlogId).Distinct()], [.. posts.Select(p => p.AuthorAccountId).Distinct()], ct);
        var topics = names.Where(b => b.Kind == BlogKind.Topic).ToDictionary(b => b.Id, b => b.Title);
        var people = names.Where(b => b.Kind == BlogKind.Personal && b.OwnerAccountId != null)
            .DistinctBy(b => b.OwnerAccountId).ToDictionary(b => b.OwnerAccountId!.Value, b => b.Title);
        await letters.SendAsync(
            account,
            Template,
            MailList.Digest,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["first"] = NotificationMailText.OneLine(posts[0].Title)!,
            },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>(StringComparer.Ordinal)
            {
                ["posts"] =
                [
                    .. posts.Select(p => new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["title"] = NotificationMailText.OneLine(p.Title)!,
                        ["url"] = letters.Url($"/u/-/{p.Id}"),
                        ["by"] = string.Join(" · ", new[]
                        {
                            NotificationMailText.OneLine(people.GetValueOrDefault(p.AuthorAccountId)) ?? "Пользователь",
                            NotificationMailText.OneLine(topics.GetValueOrDefault(p.BlogId)),
                        }.OfType<string>()),
                    }),
                ],
            },
            ct);
    }
}
