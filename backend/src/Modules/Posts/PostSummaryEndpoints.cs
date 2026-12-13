using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Posts;

/// <summary>The automatic summary of a post as the reader or its author sees it (E17-11, ADR-0271).</summary>
/// <param name="State">
/// <c>ready</c> — the summary is shown; <c>none</c> — there is none (the post is short, or not yet asked). Its author
/// also sees <c>pending</c> — being written, <c>failed</c> — the provider failed for this text, and <c>off</c> — they
/// turned it off.
/// </param>
/// <param name="Text">The summary with <c>ready</c>.</param>
/// <param name="Automatic">Always <c>true</c>: the summary is written by a model, and the page says so.</param>
/// <param name="Enabled">The author's switch; <c>true</c> for a reader.</param>
/// <param name="Manageable">The reader is the author and may turn it off or on.</param>
/// <param name="GeneratedAt">When it was written, with <c>ready</c>.</param>
public sealed record PostSummaryView(
    string State, string? Text, bool Automatic, bool Enabled, bool Manageable, DateTimeOffset? GeneratedAt);

/// <summary>The author's switch of the summary.</summary>
/// <param name="Enabled">Whether the summary is shown.</param>
public sealed record PostSummaryInput(bool? Enabled);

/// <summary>
/// <c>/api/v1/posts/{id}/summary</c> (E17-11, ADR-0271): the automatic summary of a long post, which the workers write
/// after it is published or edited, and the author's switch, which hides it at once.
/// </summary>
public sealed class PostSummaryEndpoints : IApiEndpoints
{
    private const string _route = "/posts/{id:guid}/summary";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet(_route, GetAsync)
            .WithTags("Posts")
            .Produces<PostSummaryView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostSummary")
            .WithSummary("The automatic summary of a published post; its author also sees its state and the switch");
        v1.MapPut(_route, SwitchAsync)
            .WithTags("Posts")
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<PostSummaryView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SwitchPostSummary")
            .WithSummary("Turns the automatic summary of the author's post off or on");
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        IHeldContent held,
        ILegalBlocks legalBlocks,
        CancellationToken ct)
    {
        var account = PostEndpoints.AccountOf(user);
        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        var own = post is not null && account is { } author && PostRules.MayChange(post, author);
        if (!own)
        {
            if (await PostEndpoints.HiddenProblemAsync(post, account ?? Guid.Empty, held, legalBlocks, ct) is { } hidden)
            {
                return hidden;
            }

            if (account is null && (await blogs.GuestPrivacyAsync(ct)).AuthorsHiddenFromGuests.Contains(post!.AuthorAccountId))
            {
                return ApiProblems.Forbidden(PostEndpoints.SignInRequiredCode, "Автор показывает посты только вошедшим.");
            }
        }

        var row = await db.PostSummaries.AsNoTracking().SingleOrDefaultAsync(s => s.PostId == id, ct);
        return TypedResults.Ok(View(row, own));
    }

    private static async Task<IResult> SwitchAsync(
        Guid id,
        PostSummaryInput input,
        ClaimsPrincipal user,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (input?.Enabled is not { } enabled)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["enabled"] = ["Укажите, показывать ли краткое содержание."],
            });
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (PostEndpoints.ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        var now = time.GetUtcNow();
        var row = await db.PostSummaries.SingleOrDefaultAsync(s => s.PostId == id, ct);
        if (row is null)
        {
            row = AutoSummary.For(id, now);
            db.PostSummaries.Add(row);
        }

        var turnedOn = enabled && !row.Enabled;
        row.Switch(enabled, now);
        if (turnedOn)
        {
            // The text may have changed while it was off: the workers look again.
            await outbox.Publish(new PostSummaryRequested(id), ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The workers changed the row meanwhile (or added it): read it again and switch once more.
            db.ChangeTracker.Clear();
            row = await db.PostSummaries.SingleAsync(s => s.PostId == id, ct);
            row.Switch(enabled, now);
            if (turnedOn)
            {
                await outbox.Publish(new PostSummaryRequested(id), ct);
            }

            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(View(row, own: true));
    }

    internal static PostSummaryView View(AutoSummary? row, bool own)
    {
        if (!own)
        {
            return row is { Enabled: true, Status: PostSummaryStatus.Ready, Text: { } text }
                ? new("ready", text, true, true, false, row.GeneratedAt)
                : new("none", null, true, true, false, null);
        }

        if (row is null)
        {
            return new("none", null, true, true, true, null);
        }

        if (!row.Enabled)
        {
            return new("off", null, true, false, true, null);
        }

        return row.Status switch
        {
            PostSummaryStatus.Ready => new("ready", row.Text, true, true, true, row.GeneratedAt),
            PostSummaryStatus.Pending => new("pending", null, true, true, true, null),
            PostSummaryStatus.Failed => new("failed", null, true, true, true, null),
            _ => new("none", null, true, true, true, null),
        };
    }
}
