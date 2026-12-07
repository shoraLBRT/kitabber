using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Moderation;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// The marks of moderation that keep a published post out of the feeds (#589), in the tables of the Moderation module:
/// a hold of the antispam (ADR-0172), a block by law (ADR-0191) and a removal from the feeds (ADR-0169).
/// </summary>
internal static class ModerationMarks
{
    /// <summary>The kind of a hold; the other marks are named by <see cref="SanctionKinds"/>.</summary>
    public const string AntispamHold = "antispam_hold";

    public static async Task PutAsync(
        IServiceProvider services, string kind, Guid postId, DateTimeOffset at, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModerationDbContext>();
        var author = Guid.CreateVersion7();
        if (kind == AntispamHold)
        {
            db.ReviewItems.Add(ReviewItem.Pending(
                SpamContentKinds.Post, postId, postId, author, "Текст", ["stop_word"], held: true, at));
        }
        else
        {
            db.Sanctions.Add(Sanction.Put(postId, author, kind, "spam", null, null, Guid.CreateVersion7(), at));
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Approves every held post and lifts every sanction.</summary>
    public static async Task LiftAllAsync(IServiceProvider services, DateTimeOffset at, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModerationDbContext>();
        await db.ReviewItems.ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, ReviewStatuses.Approved), ct);
        foreach (var sanction in await db.Sanctions.ToListAsync(ct))
        {
            sanction.Lift(Guid.CreateVersion7(), at);
        }

        await db.SaveChangesAsync(ct);
    }
}
