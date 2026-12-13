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

/// <summary>The reading of a post aloud as the reader or its author sees it (E17-12, ADR-0272).</summary>
/// <param name="State">
/// <c>ready</c> — the player is shown; <c>none</c> — there is nothing to play (the post is short, or not yet asked). Its
/// author also sees <c>pending</c> — being made, <c>failed</c> — the provider failed for this text, and <c>off</c> — they
/// turned it off.
/// </param>
/// <param name="Url">With <c>ready</c>, where the player takes the file: a path of this API, served in byte ranges.</param>
/// <param name="Automatic">Always <c>true</c>: the voice is synthesised, and the page says so.</param>
/// <param name="Enabled">The author's switch; <c>true</c> for a reader.</param>
/// <param name="Manageable">The reader is the author and may turn it off or on.</param>
/// <param name="GeneratedAt">When it was made, with <c>ready</c>.</param>
public sealed record PostAudioView(
    string State, string? Url, bool Automatic, bool Enabled, bool Manageable, DateTimeOffset? GeneratedAt);

/// <summary>The author's switch of the reading.</summary>
/// <param name="Enabled">Whether the post is read aloud.</param>
public sealed record PostAudioInput(bool? Enabled);

/// <summary>
/// <c>/api/v1/posts/{id}/audio</c> (E17-12, ADR-0272): the reading of a long post aloud, which the workers make after it
/// is published or edited, and the author's switch, which hides it at once.
/// </summary>
public sealed class PostAudioEndpoints : IApiEndpoints
{
    private const string _route = "/posts/{id:guid}/audio";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet(_route, GetAsync)
            .WithTags("Posts")
            .Produces<PostAudioView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostAudio")
            .WithSummary("The reading of a published post aloud; its author also sees its state and the switch");
        v1.MapPut(_route, SwitchAsync)
            .WithTags("Posts")
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<PostAudioView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SwitchPostAudio")
            .WithSummary("Turns the reading of the author's post aloud off or on");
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

        var row = await db.PostAudios.AsNoTracking().SingleOrDefaultAsync(a => a.PostId == id, ct);
        return TypedResults.Ok(View(row, own));
    }

    private static async Task<IResult> SwitchAsync(
        Guid id,
        PostAudioInput input,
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
                ["enabled"] = ["Укажите, озвучивать ли пост."],
            });
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (PostEndpoints.ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        var now = time.GetUtcNow();
        var row = await db.PostAudios.SingleOrDefaultAsync(a => a.PostId == id, ct);
        if (row is null)
        {
            row = PostAudio.For(id, now);
            db.PostAudios.Add(row);
        }

        var changed = row.Enabled != enabled;
        row.Switch(enabled, now);
        if (changed)
        {
            // Off: the workers remove the file. On: the text may have changed while it was off, so they look again.
            await outbox.Publish(new PostAudioRequested(id), ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The workers changed the row meanwhile (or added it): read it again and switch once more.
            db.ChangeTracker.Clear();
            row = await db.PostAudios.SingleAsync(a => a.PostId == id, ct);
            row.Switch(enabled, now);
            if (changed)
            {
                await outbox.Publish(new PostAudioRequested(id), ct);
            }

            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(View(row, own: true));
    }

    internal static PostAudioView View(PostAudio? row, bool own)
    {
        if (!own)
        {
            return row is { Enabled: true, Status: PostAudioStatus.Ready, MediaId: { } media }
                ? new("ready", PostAudioRules.PathOf(media), true, true, false, row.GeneratedAt)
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

        return row switch
        {
            { Status: PostAudioStatus.Ready, MediaId: { } media } =>
                new("ready", PostAudioRules.PathOf(media), true, true, true, row.GeneratedAt),
            { Status: PostAudioStatus.Pending } => new("pending", null, true, true, true, null),
            { Status: PostAudioStatus.Failed } => new("failed", null, true, true, true, null),
            _ => new("none", null, true, true, true, null),
        };
    }
}
