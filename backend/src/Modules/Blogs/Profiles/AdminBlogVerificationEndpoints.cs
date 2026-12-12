using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Blogs.Profiles;

/// <summary>Puts or takes the mark of authenticity of a personal blog (E16-09, ADR-0259).</summary>
/// <param name="Verified"><c>true</c> puts the mark, <c>false</c> takes it.</param>
/// <param name="Note">
/// What the administrator writes about the grounds, at most <see cref="AdminBlogVerificationEndpoints.NoteMaxLength"/>
/// characters; it goes into the moderators' journal only. Optional.
/// </param>
public sealed record BlogVerificationInput(bool Verified, string? Note = null);

/// <summary>The mark of authenticity of a personal blog as the admin panel shows it (ADR-0259).</summary>
/// <param name="BlogId">The personal blog.</param>
/// <param name="Verified">The blog carries the mark.</param>
/// <param name="VerifiedAt">When the mark was put; <c>null</c> without it.</param>
public sealed record BlogVerificationView(Guid BlogId, bool Verified, DateTimeOffset? VerifiedAt);

/// <summary>
/// <c>/api/v1/admin/blogs/{blogId}/verification</c> (E16-09, ADR-0259): an administrator (<c>blogs.verify</c>) puts and
/// takes the free mark of authenticity of a personal blog. Every change goes into the moderators' journal through
/// <see cref="BlogVerificationChanged"/>; a repeat of the current state changes and journals nothing.
/// </summary>
public sealed class AdminBlogVerificationEndpoints : IApiEndpoints
{
    /// <summary>The problem code of a blog that cannot carry the mark: a topic.</summary>
    public const string NotPersonalCode = "blogs.verification_not_personal";

    /// <summary>The most characters of the note.</summary>
    public const int NoteMaxLength = 500;

    private const string _exemption = "Marking a blog as authentic is an admin's act, not the account's own content.";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var blogs = v1.MapGroup("/admin/blogs").WithTags("Admin")
            .RequireAuthorization(Permissions.Policy(Permissions.BlogsVerify));
        blogs.MapPut("/{blogId:guid}/verification", SetAsync)
            .AllowedWhileRestricted(_exemption)
            .Produces<BlogVerificationView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetBlogVerification")
            .WithSummary("Puts or takes the free mark of authenticity of a personal blog; the change is journaled");
    }

    private static async Task<IResult> SetAsync(
        Guid blogId,
        BlogVerificationInput input,
        ClaimsPrincipal user,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (note?.Length > NoteMaxLength)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["note"] = [$"Не длиннее {NoteMaxLength} символов."],
            });
        }

        if (await db.Subsites.SingleOrDefaultAsync(s => s.Id == blogId, ct) is not { } blog || blog.ErasedAt is not null)
        {
            return ApiProblems.NotFound(ProfileEndpoints.ProfileNotFoundCode);
        }

        if (blog.Type != SubsiteType.Personal || blog.OwnerAccountId is not { } owner)
        {
            return ApiProblems.Conflict(NotPersonalCode, "Отметку подлинности ставят только личному блогу.");
        }

        if ((blog.VerifiedAt is not null) != input.Verified)
        {
            var now = time.GetUtcNow();
            blog.SetVerified(input.Verified ? now : null);
            await outbox.Publish(
                new BlogVerificationChanged(
                    blog.Id, owner, input.Verified, ProfileEndpoints.AccountOf(user) ?? Guid.Empty, note, now),
                ct);
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(View(blog));
    }

    private static BlogVerificationView View(Subsite blog) => new(blog.Id, blog.VerifiedAt is not null, blog.VerifiedAt);
}
