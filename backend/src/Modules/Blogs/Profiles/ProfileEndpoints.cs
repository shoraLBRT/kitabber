using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Blogs.Profiles;

/// <summary>The profile of a blog (FR-PROFILE).</summary>
/// <param name="Id">The blog's identifier.</param>
/// <param name="Type"><c>personal</c> or <c>topic</c>.</param>
/// <param name="Name">At most 25 characters; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
/// <param name="Description">At most 160 characters.</param>
/// <param name="RegisteredAt">When the owner registered; only the owner sees it.</param>
/// <param name="AvatarId">
/// The avatar: an image uploaded through <c>POST /api/v1/media</c>; <c>null</c> when there is none.
/// </param>
/// <param name="AvatarUrl">
/// The avatar to show: a signed imgproxy link to a WebP square of <see cref="ProfileEndpoints.AvatarSide"/> pixels
/// (ADR-0037); <c>null</c> when there is no avatar.
/// </param>
/// <param name="AvatarSources">
/// The same avatar for every screen density (ADR-0040): WebP squares of <see cref="ProfileEndpoints.AvatarSides"/>
/// pixels, narrowest first, for the <c>srcset</c> of the picture; empty when there is no avatar.
/// </param>
/// <param name="Cover">The cover of the header (E04-04, ADR-0079); <c>null</c> when there is none.</param>
/// <param name="Owner">
/// The owner of a topic (E11-01, ADR-0082): the personal blog of the account that runs it; <c>null</c> for a personal
/// blog (its owner is the blog itself) and for a topic whose owner has no personal blog yet.
/// </param>
/// <param name="SubscriberCount">How many accounts follow the blog (E11-03, ADR-0085).</param>
/// <param name="SubscriptionCount">
/// How many blogs and topics the owner of a personal blog follows (ADR-0085); <c>null</c> for a topic.
/// </param>
/// <param name="Subscribed">The reader follows the blog (ADR-0085); <c>false</c> for a guest.</param>
/// <param name="NicknameChangeableFrom">
/// From when the owner may change the nickname again (E04-05, ADR-0090): 30 days after the last change; <c>null</c> when it
/// was never changed and for everyone but the owner of a personal blog.
/// </param>
/// <param name="AccountId">
/// The account that owns a personal blog (E11-06): what a reader blocks from the blog's page, the same id a post's
/// <c>authorAccountId</c> gives; <c>null</c> for a topic.
/// </param>
/// <param name="Blocked">
/// The reader blocked the owner of this personal blog (E11-06, ADR-0091); <c>false</c> for a guest, for the owner and
/// for a topic.
/// </param>
/// <param name="OnboardingPending">
/// The owner has not been through the onboarding yet (E03-10, ADR-0102), so the site offers it after sign-in; only the
/// owner of a personal blog ever sees <c>true</c>.
/// </param>
/// <param name="NotifyNewPosts">
/// The reader turned on the notifications about new posts of the blog (E11-04, ADR-0118); <c>false</c> for a guest and
/// for a reader who is not subscribed.
/// </param>
/// <param name="Hidden">
/// The owner hid the profile (E04-10, ADR-0128), so the page asks search engines not to index it. A guest then gets only
/// the name, the nickname and the avatar: no description, cover, numbers, lists or tabs.
/// </param>
/// <param name="Rules">
/// The rules of a topic (E11-10, ADR-0197): plain text of at most 2000 characters that its owner sets on the management
/// page; the topic's page and the editor show them. <c>null</c> when the topic has none and for a personal blog.
/// </param>
/// <param name="OpenGraphImage">
/// The picture of a link to the blog (E17-01, ADR-0207), what <c>og:image</c> names: the absolute link of the avatar as a
/// JPEG square of <see cref="ProfileEndpoints.OpenGraphSide"/> pixels; <c>null</c> when there is no avatar.
/// </param>
/// <param name="NoIndex">
/// The owner asks search engines not to index the blog and the posts in it (ADR-0228), so their pages are marked
/// <c>noindex</c>. Nothing is kept from readers. Always <c>false</c> for a topic.
/// </param>
/// <param name="Verified">
/// The administration marked the personal blog as authentic (E16-09, ADR-0259): the page shows the mark beside the name.
/// Free and never asked for by the blog itself; always <c>false</c> for a topic.
/// </param>
public sealed record Profile(
    Guid Id,
    string Type,
    string? Name,
    string? Nickname,
    string? Description,
    DateTimeOffset? RegisteredAt,
    Guid? AvatarId,
    Uri? AvatarUrl,
    IReadOnlyList<ImageSource> AvatarSources,
    ProfileCover? Cover,
    ProfileOwner? Owner = null,
    int SubscriberCount = 0,
    int? SubscriptionCount = null,
    bool Subscribed = false,
    DateTimeOffset? NicknameChangeableFrom = null,
    Guid? AccountId = null,
    bool Blocked = false,
    bool OnboardingPending = false,
    bool NotifyNewPosts = false,
    bool Hidden = false,
    string? Rules = null,
    Uri? OpenGraphImage = null,
    bool NoIndex = false,
    bool Verified = false);

/// <summary>The privacy of the own personal blog (E04-10, FR-PROFILE, ADR-0128).</summary>
/// <param name="HiddenProfile">
/// The profile is hidden: guests see only its name, nickname and avatar, search engines are asked not to index it.
/// </param>
/// <param name="ShowPostsToEveryone">
/// «Показывать посты всем»: the posts of a hidden profile stay in the feeds and on their pages for guests. Off, guests see
/// none of them. Without a hidden profile it changes nothing; <c>true</c> when it is missing.
/// </param>
public sealed record ProfilePrivacy(bool HiddenProfile, bool ShowPostsToEveryone = true);

/// <summary>«Кто может комментировать по умолчанию» of the own personal blog (E09-14, FR-PROFILE, ADR-0166).</summary>
/// <param name="Comments">
/// <c>everyone</c>, <c>subscribers</c> or <c>nobody</c>: what a new post starts with; each post may still choose its own.
/// </param>
public sealed record BlogCommentSettings(string Comments);

/// <summary>Whether search engines may index the own personal blog (spec.md §6, ADR-0228).</summary>
/// <param name="NoIndex">
/// The blog's page and the posts in it ask search engines not to index them and are not in the sitemap. Readers, the
/// feeds and RSS are not affected; the owner's posts in topics follow their own choice.
/// </param>
public sealed record BlogIndexingSettings(bool NoIndex);

/// <summary>«Показывать, когда я онлайн» of the own personal blog (E04-09, FR-PROFILE, ADR-0231).</summary>
/// <param name="ShowOnline">
/// Signed-in readers see on the blog's page that its owner is online. Off, nobody does, and the owner sees nobody's status.
/// </param>
public sealed record BlogPresenceSettings(bool ShowOnline);

/// <summary>A new nickname of the own personal blog (E04-05, ADR-0090).</summary>
/// <param name="Nickname">
/// 3 to 32 Latin letters, digits and <c>_</c>, starting with a letter; with or without <c>@</c>, any case.
/// </param>
public sealed record NicknameInput(string? Nickname);

/// <summary>Whether the signed-in account may take a nickname for the personal blog (#415, ADR-0090).</summary>
/// <param name="Available">
/// It has the right form, is not reserved and belongs to no other blog or topic. The 30 days between changes are not counted.
/// </param>
/// <param name="Message">Why it is not available, in the words the change refuses it with; <c>null</c> when it is.</param>
public sealed record NicknameCheck(bool Available, string? Message);

/// <summary>The owner of a topic as its page shows it (ADR-0082): the owner's personal blog.</summary>
/// <param name="Id">The owner's personal blog.</param>
/// <param name="Name">Its name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">Its short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
public sealed record ProfileOwner(Guid Id, string? Name, string? Nickname);

/// <summary>The cover of a blog's header (E04-04, ADR-0079): the whole picture and which part of it the header shows.</summary>
/// <param name="Id">The image uploaded through <c>POST /api/v1/media</c>.</param>
/// <param name="Position">
/// The vertical offset of the shown part in percent, 0 (the top edge of the picture) to 100 (the bottom edge), for CSS
/// <c>object-position: 50% {Position}%</c>; the header keeps one proportion on every screen, so it shows the same part.
/// </param>
/// <param name="Sources">
/// The whole picture scaled to the widths of <see cref="ProfileEndpoints.CoverWidths"/> (WebP, ADR-0040), narrowest first.
/// </param>
/// <param name="Preview">The dominant colour and the blurred stand-in until it loads (ADR-0067); <c>null</c> when it has none.</param>
public sealed record ProfileCover(Guid Id, int Position, IReadOnlyList<ImageSource> Sources, ImagePreview? Preview);

/// <summary>A new cover or a new position of the cover (E04-04, ADR-0079).</summary>
/// <param name="MediaId">An image the owner uploaded through <c>POST /api/v1/media</c>.</param>
/// <param name="Position">The vertical offset in percent, 0 to 100; 50 when it is missing.</param>
public sealed record CoverInput(Guid MediaId, int Position = SubsiteRules.CoverPositionDefault);

/// <summary>What the owner edits in the profile (E04-03). Every field is replaced: missing or empty clears it.</summary>
/// <param name="Name">The name, at most 25 characters.</param>
/// <param name="Description">The description, at most 160 characters.</param>
/// <param name="AvatarId">An image the owner uploaded through <c>POST /api/v1/media</c>; <c>null</c> removes the avatar.</param>
public sealed record ProfileInput(string? Name = null, string? Description = null, Guid? AvatarId = null);

/// <summary>
/// <c>/api/v1/profiles</c> (FR-PROFILE, ADR-0025): a blog's profile by its identifier or by its nickname, and the
/// personal blog of an account (the author of a post, ADR-0050), open to everyone, and the signed-in account's own profile, which its owner edits (E04-03: name, description, avatar; E04-05,
/// ADR-0090: the nickname, once in 30 days).
/// </summary>
public sealed class ProfileEndpoints : IApiEndpoints
{
    public const string ProfileNotFoundCode = "profile_not_found";

    /// <summary>The problem code of what a hidden profile shows to signed-in readers only (ADR-0128).</summary>
    public const string ProfileHiddenCode = "blogs.profile_hidden";

    /// <summary>The problem code of the profile of a frozen account (E03-11, ADR-0180), for everyone but its owner.</summary>
    public const string ProfileFrozenCode = "blogs.profile_frozen";

    /// <summary>The problem code of the profile of an erased account (E03-11, ADR-0180).</summary>
    public const string ProfileDeletedCode = "blogs.profile_deleted";

    /// <summary>The problem code of a nickname change sooner than 30 days after the last one (ADR-0090).</summary>
    public const string NicknameChangeTooSoonCode = "blogs.nickname_change_too_soon";

    /// <summary>The rate limit of <c>GET /api/v1/profiles/me/nickname/check</c>: per account.</summary>
    public const string NicknameCheckPolicy = "blogs.nickname-check";

    /// <summary>Thirty checks a minute per account: typing with the form's pause asks fewer, and lists are slow to probe.</summary>
    public static RateLimitPolicy NicknameCheckPolicyDefaults { get; } = new(30, TimeSpan.FromMinutes(1));

    private const string _nicknameForm = "Никнейм — от 3 до 32 латинских букв, цифр и _, начинается с буквы.";

    /// <summary>The side of the delivered avatar: twice the largest avatar on the site (64 px), for dense screens.</summary>
    public const int AvatarSide = 128;

    /// <summary>
    /// The sides of the avatar sources (ADR-0040): the largest avatar on the site (64 px) at one, two and three device
    /// pixels per CSS pixel.
    /// </summary>
    public static readonly IReadOnlyList<int> AvatarSides = [64, AvatarSide, 192];

    /// <summary>The side of the avatar as the preview of a link shows it (E17-01, ADR-0207), in JPEG as ADR-0150 has it.</summary>
    public const int OpenGraphSide = 512;

    private static readonly ImageVariant _avatar = ImageVariant.Square(AvatarSide, ImageFormat.WebP);

    private static readonly ImageVariant _openGraph = ImageVariant.Square(OpenGraphSide, ImageFormat.Jpeg);

    internal static readonly IReadOnlyList<ImageVariant> AvatarSourceVariants =
        [.. AvatarSides.Select(side => ImageVariant.Square(side, ImageFormat.WebP))];

    /// <summary>
    /// The widths of the cover sources (ADR-0079): the header at a phone's width and at the feed column's width, at one,
    /// two and three device pixels per CSS pixel. The picture is kept whole, so the header picks the part it shows.
    /// </summary>
    public static readonly IReadOnlyList<int> CoverWidths = [400, 640, 800, 1280, 1920];

    internal static readonly IReadOnlyList<ImageVariant> CoverSourceVariants =
        [.. CoverWidths.Select(width => ImageVariant.ToWidth(width, ImageFormat.WebP))];

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var profiles = v1.MapGroup("/profiles").WithTags("Profiles");
        profiles.MapGet("/me", GetOwnAsync)
            .RequireAuthorization()
            .Produces<Profile>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnProfile")
            .WithSummary("The signed-in account's personal blog");
        profiles.MapPut("/me", UpdateOwnAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<Profile>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UpdateOwnProfile")
            .WithSummary("Replaces the name, the description and the avatar of the signed-in account's personal blog");
        profiles.MapPut("/me/nickname", ChangeOwnNicknameAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<Profile>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeOwnNickname")
            .WithSummary("Changes the nickname of the signed-in account's personal blog: free, not reserved, once in 30 days");
        profiles.MapGet("/me/nickname/check", CheckOwnNicknameAsync)
            .RequireAuthorization()
            .WithRateLimit(NicknameCheckPolicy)
            .Produces<NicknameCheck>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("CheckOwnNickname")
            .WithSummary("Whether the signed-in account may take a nickname, by the rules of the change; changes nothing");
        profiles.MapPut("/me/cover", SetOwnCoverAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<Profile>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("SetOwnCover")
            .WithSummary("Sets the cover of the signed-in account's personal blog, or moves it to a new position");
        profiles.MapDelete("/me/cover", RemoveOwnCoverAsync)
            .AllowedWhileRestricted("Removing one's own cover cleans up and shows nothing new.")
            .RequireAuthorization()
            .Produces<Profile>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("RemoveOwnCover")
            .WithSummary("Removes the cover of the signed-in account's personal blog");
        profiles.MapGet("/me/privacy", GetOwnPrivacyAsync)
            .RequireAuthorization()
            .Produces<ProfilePrivacy>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnProfilePrivacy")
            .WithSummary("Whether the signed-in account's personal blog is hidden and shows its posts to everyone");
        profiles.MapPut("/me/privacy", UpdateOwnPrivacyAsync)
            .AllowedWhileRestricted("Privacy is the account's own setting.")
            .RequireAuthorization()
            .Produces<ProfilePrivacy>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UpdateOwnProfilePrivacy")
            .WithSummary("Hides or shows the signed-in account's personal blog and its posts to guests (ADR-0128)");
        profiles.MapGet("/me/comments", GetOwnCommentSettingsAsync)
            .RequireAuthorization()
            .Produces<BlogCommentSettings>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnBlogCommentSettings")
            .WithSummary("Who may comment on the new posts of the signed-in account's personal blog by default");
        profiles.MapPut("/me/comments", UpdateOwnCommentSettingsAsync)
            .AllowedWhileRestricted("Who may comment in one's blog is the account's own setting.")
            .RequireAuthorization()
            .Produces<BlogCommentSettings>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UpdateOwnBlogCommentSettings")
            .WithSummary("Sets who may comment on the new posts of the signed-in account's personal blog (ADR-0166)");
        profiles.MapGet("/me/indexing", GetOwnIndexingAsync)
            .RequireAuthorization()
            .Produces<BlogIndexingSettings>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnBlogIndexing")
            .WithSummary("Whether the signed-in account's personal blog asks search engines not to index it");
        profiles.MapPut("/me/indexing", UpdateOwnIndexingAsync)
            .AllowedWhileRestricted("Whether search engines index one's blog is the account's own setting.")
            .RequireAuthorization()
            .Produces<BlogIndexingSettings>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UpdateOwnBlogIndexing")
            .WithSummary("Closes the signed-in account's personal blog and its posts to search engines or opens them (ADR-0228)");
        profiles.MapGet("/me/presence", GetOwnPresenceAsync)
            .RequireAuthorization()
            .Produces<BlogPresenceSettings>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnPresenceSettings")
            .WithSummary("Whether the signed-in account shows others when it is online");
        profiles.MapPut("/me/presence", UpdateOwnPresenceAsync)
            .AllowedWhileRestricted("Whether others see one online is the account's own setting.")
            .RequireAuthorization()
            .Produces<BlogPresenceSettings>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UpdateOwnPresenceSettings")
            .WithSummary("Shows or hides the signed-in account's online status; hiding it hides the others' too (ADR-0231)");
        profiles.MapGet("/{id:guid}", GetByIdAsync)
            .Produces<Profile>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetProfile")
            .WithSummary("A blog's profile by its identifier");
        profiles.MapGet("/by-nickname/{nickname}", GetByNicknameAsync)
            .Produces<Profile>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetProfileByNickname")
            .WithSummary("A blog's profile by its nickname (with or without @, any case)");
        profiles.MapGet("/by-account/{accountId:guid}", GetByAccountAsync)
            .Produces<Profile>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetProfileByAccount")
            .WithSummary("The personal blog of an account, such as the author of a post (ADR-0050)");
    }

    private static async Task<IResult> GetOwnAsync(
        ClaimsPrincipal user, PersonalBlogs blogs, BlogsDbContext db, IMediaLibrary media, CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        return TypedResults.Ok(await ViewAsync(await blogs.EnsureAsync(accountId, ct), accountId, db, media, ct));
    }

    /// <summary>The answer to a guest asking for what a hidden profile keeps (ADR-0128): 403 <see cref="ProfileHiddenCode"/>.</summary>
    internal static IResult HiddenProblem() =>
        ApiProblems.Forbidden(ProfileHiddenCode, "Профиль скрыт: его видят только вошедшие.");

    private static async Task<IResult> GetOwnPrivacyAsync(ClaimsPrincipal user, PersonalBlogs blogs, CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        return TypedResults.Ok(new ProfilePrivacy(blog.HiddenProfile, blog.ShowPostsToEveryone));
    }

    private static async Task<IResult> UpdateOwnPrivacyAsync(
        ProfilePrivacy input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        GuestPrivacyCache guestPrivacy,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        blog.SetPrivacy(input.HiddenProfile, input.ShowPostsToEveryone);
        await db.SaveChangesAsync(ct);
        await guestPrivacy.DropAsync(ct);
        return TypedResults.Ok(new ProfilePrivacy(blog.HiddenProfile, blog.ShowPostsToEveryone));
    }

    private static async Task<IResult> GetOwnIndexingAsync(ClaimsPrincipal user, PersonalBlogs blogs, CancellationToken ct) =>
        AccountOf(user) is { } accountId
            ? TypedResults.Ok(new BlogIndexingSettings((await blogs.EnsureAsync(accountId, ct)).NoIndex))
            : TypedResults.Unauthorized();

    private static async Task<IResult> UpdateOwnIndexingAsync(
        BlogIndexingSettings input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        blog.SetNoIndex(input.NoIndex);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new BlogIndexingSettings(blog.NoIndex));
    }

    private static async Task<IResult> GetOwnPresenceAsync(ClaimsPrincipal user, PersonalBlogs blogs, CancellationToken ct) =>
        AccountOf(user) is { } accountId
            ? TypedResults.Ok(new BlogPresenceSettings((await blogs.EnsureAsync(accountId, ct)).ShowOnline))
            : TypedResults.Unauthorized();

    // Open pages follow within PresenceMonitor.Interval: the channel asks PresenceRules again on every look.
    private static async Task<IResult> UpdateOwnPresenceAsync(
        BlogPresenceSettings input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        blog.SetShowOnline(input.ShowOnline);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new BlogPresenceSettings(blog.ShowOnline));
    }

    /// <summary>The names of <see cref="BlogCommentPolicy"/> in the API, as a post names its own (ADR-0150, ADR-0166).</summary>
    internal static readonly IReadOnlyDictionary<BlogCommentPolicy, string> CommentPolicyNames =
        new Dictionary<BlogCommentPolicy, string>
        {
            [BlogCommentPolicy.Everyone] = "everyone",
            [BlogCommentPolicy.Subscribers] = "subscribers",
            [BlogCommentPolicy.Nobody] = "nobody",
        };

    private static async Task<IResult> GetOwnCommentSettingsAsync(
        ClaimsPrincipal user, PersonalBlogs blogs, CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        return TypedResults.Ok(new BlogCommentSettings(CommentPolicyNames[blog.CommentDefault]));
    }

    private static async Task<IResult> UpdateOwnCommentSettingsAsync(
        BlogCommentSettings input, ClaimsPrincipal user, PersonalBlogs blogs, BlogsDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var chosen = CommentPolicyNames
            .Where(p => string.Equals(p.Value, input.Comments?.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(p => (BlogCommentPolicy?)p.Key)
            .FirstOrDefault();
        if (chosen is not { } policy)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["comments"] = ["Кто может комментировать — everyone, subscribers или nobody."],
            });
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        blog.SetCommentDefault(policy);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new BlogCommentSettings(CommentPolicyNames[blog.CommentDefault]));
    }

    private static async Task<IResult> UpdateOwnAsync(
        ProfileInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        IMediaLibrary media,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        if (!SubsiteRules.IsValidName(input.Name))
        {
            errors["name"] = [$"Название — не длиннее {SubsiteRules.NameMaxLength} символов."];
        }

        if (!SubsiteRules.IsValidDescription(input.Description))
        {
            errors["description"] = [$"Описание — не длиннее {SubsiteRules.DescriptionMaxLength} символов."];
        }

        if (input.AvatarId is { } avatarId && await AvatarProblemAsync(avatarId, accountId, media, ct) is { } avatarProblem)
        {
            errors["avatarId"] = [avatarProblem];
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        blog.Rename(input.Name);
        blog.Describe(input.Description);
        blog.SetAvatar(input.AvatarId);
        // What search finds the blog by may have changed (ADR-0094); the event goes with the change.
        await outbox.Publish(new BlogChanged(blog.Id, time.GetUtcNow()), ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ViewAsync(blog, accountId, db, media, ct));
    }

    // E04-05, ADR-0090: the form, the reserved addresses and the stop list, then the 30 days, then whether another blog or
    // topic has the nickname or gave it up lately. The nickname the blog gives up leads to the new one from then on.
    private static async Task<IResult> ChangeOwnNicknameAsync(
        NicknameInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        IMediaLibrary media,
        TopicStopList stopList,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (!TryReadNickname(input.Nickname, await stopList.WordsAsync(ct), out var nickname, out var refusal))
        {
            return NicknameProblem(refusal);
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        if (nickname == blog.Nickname)
        {
            return TypedResults.Ok(await ViewAsync(blog, accountId, db, media, ct));
        }

        var now = time.GetUtcNow();
        if (blog.Nickname is not null && !blog.CanChangeNicknameAt(now))
        {
            return ApiProblems.Conflict(
                NicknameChangeTooSoonCode,
                $"Никнейм можно менять раз в {SubsiteRules.NicknameChangeInterval.Days} дней; "
                + $"следующая смена — с {blog.NicknameChangeableFrom:yyyy-MM-dd}.");
        }

        if (await BlogAddresses.IsTakenAsync(db, nickname, blog.Id, now, ct))
        {
            return NicknameProblem(_nicknameTaken);
        }

        await BlogAddresses.ClaimAsync(db, nickname, ct);
        if (blog.ChangeNickname(nickname, now) is { } former)
        {
            BlogAddresses.Release(db, former, blog.Id, now);
        }

        await outbox.Publish(new BlogChanged(blog.Id, now), ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (BlogAddresses.IsAddressRace(e))
        {
            // Someone took the nickname between the check and the save.
            return NicknameProblem(_nicknameTaken);
        }

        return TypedResults.Ok(await ViewAsync(blog, accountId, db, media, ct));
    }

    // #415, ADR-0090: the rules of the change without the 30 days, for the form to ask as the person types. It only reads:
    // an account whose personal blog is not made yet is compared with every blog.
    private static async Task<IResult> CheckOwnNicknameAsync(
        [FromQuery] string? nickname,
        ClaimsPrincipal user,
        BlogsDbContext db,
        TopicStopList stopList,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (!TryReadNickname(nickname, await stopList.WordsAsync(ct), out var wanted, out var refusal))
        {
            return TypedResults.Ok(new NicknameCheck(false, refusal));
        }

        var blogId = await db.Subsites
            .Where(s => s.OwnerAccountId == accountId && s.Type == SubsiteType.Personal)
            .Select(s => (Guid?)s.Id)
            .SingleOrDefaultAsync(ct);
        return TypedResults.Ok(await BlogAddresses.IsTakenAsync(db, wanted, blogId, time.GetUtcNow(), ct)
            ? new NicknameCheck(false, _nicknameTaken)
            : new NicknameCheck(true, null));
    }

    /// <summary>The nickname in the stored form, or why its form, the reserved addresses or the stop list refuse it.</summary>
    private static bool TryReadNickname(
        string? input,
        IReadOnlyList<string> stopWords,
        [NotNullWhen(true)] out string? nickname,
        [NotNullWhen(false)] out string? refusal)
    {
        nickname = SubsiteRules.NormalizeNickname(input);
        refusal = nickname is null
            ? string.IsNullOrWhiteSpace(input) ? "Укажите никнейм." : _nicknameForm
            : BlogAddresses.IsRefused(nickname, stopWords) ? "Такой никнейм выбрать нельзя." : null;
        return refusal is null;
    }

    private const string _nicknameTaken = "Этот никнейм уже занят блогом или темой.";

    private static IResult NicknameProblem(string message) =>
        ApiProblems.Validation(new Dictionary<string, string[]> { ["nickname"] = [message] });

    private static async Task<IResult> SetOwnCoverAsync(
        CoverInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        IMediaLibrary media,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        if (await ImageProblemAsync(input.MediaId, accountId, "Обложка — это изображение.", media, ct) is { } coverProblem)
        {
            errors["mediaId"] = [coverProblem];
        }

        if (!SubsiteRules.IsValidCoverPosition(input.Position))
        {
            errors["position"] = [$"Положение обложки — от 0 до {SubsiteRules.CoverPositionMax}."];
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        blog.SetCover(input.MediaId, input.Position);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ViewAsync(blog, accountId, db, media, ct));
    }

    private static async Task<IResult> RemoveOwnCoverAsync(
        ClaimsPrincipal user, PersonalBlogs blogs, BlogsDbContext db, IMediaLibrary media, CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(accountId, ct);
        blog.RemoveCover();
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ViewAsync(blog, accountId, db, media, ct));
    }

    internal static Task<string?> AvatarProblemAsync(Guid avatarId, Guid accountId, IMediaLibrary media, CancellationToken ct) =>
        ImageProblemAsync(avatarId, accountId, "Аватар — это изображение.", media, ct);

    // Someone else's file is answered as a missing one, so the owner of a file is not given away (ADR-0034).
    internal static async Task<string?> ImageProblemAsync(
        Guid mediaId, Guid accountId, string notImage, IMediaLibrary media, CancellationToken ct) =>
        await media.FindAsync(mediaId, ct) switch
        {
            null => "Такого загруженного файла нет.",
            { } file when file.OwnerAccountId != accountId => "Такого загруженного файла нет.",
            { Kind: not MediaFileKind.Image } => notImage,
            _ => null,
        };

    private static async Task<IResult> GetByIdAsync(
        Guid id, ClaimsPrincipal user, BlogsDbContext db, IMediaLibrary media, IBlockList blocks,
        CancellationToken ct) =>
        await AnswerAsync(
            await ShownAsync(db, await db.Subsites.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct), ct),
            AccountOf(user), db, media, blocks, ct);

    // The profile of a frozen or erased account (E03-11, ADR-0180) is closed to everyone but its owner: 404 with a code
    // that tells the page which of the two it is.
    private static async Task<IResult> AnswerAsync(
        Subsite? blog, Guid? viewer, BlogsDbContext db, IMediaLibrary media, IBlockList blocks, CancellationToken ct)
    {
        if (blog is null)
        {
            return ApiProblems.NotFound(ProfileNotFoundCode);
        }

        if (blog.ErasedAt is not null)
        {
            return ApiProblems.NotFound(ProfileDeletedCode);
        }

        if (blog.FrozenAt is not null && (viewer is null || viewer != blog.OwnerAccountId))
        {
            return ApiProblems.NotFound(ProfileFrozenCode);
        }

        return TypedResults.Ok(await ReadAsync(blog, viewer, db, media, blocks, ct));
    }

    // What a reader gets of a blog (ADR-0176): a merged topic answers with the topic it was merged into, and a topic the
    // administration hid is not found.
    private static async Task<Subsite?> ShownAsync(BlogsDbContext db, Subsite? blog, CancellationToken ct)
    {
        if (blog?.MergedIntoId is { } into)
        {
            blog = await db.Subsites.AsNoTracking().SingleOrDefaultAsync(s => s.Id == into, ct);
        }

        return blog is { HiddenByAdmin: true } ? null : blog;
    }

    // Only finds the blog: a reader's request never creates a personal blog for someone else's account.
    private static async Task<IResult> GetByAccountAsync(
        Guid accountId, ClaimsPrincipal user, BlogsDbContext db, IMediaLibrary media, IBlockList blocks,
        CancellationToken ct) =>
        await AnswerAsync(
            await db.Subsites.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Type == SubsiteType.Personal && s.OwnerAccountId == accountId, ct),
            AccountOf(user), db, media, blocks, ct);

    private static async Task<IResult> GetByNicknameAsync(
        string nickname, ClaimsPrincipal user, BlogsDbContext db, IMediaLibrary media, IBlockList blocks,
        CancellationToken ct)
    {
        if (SubsiteRules.NormalizeNickname(nickname) is not { } normalized)
        {
            return NicknameProblem(_nicknameForm);
        }

        // A nickname the blog gave up answers with the blog as it is now (ADR-0090): its nickname differs from the one
        // asked for, and the site leads to the blog's own address the way it does for another case of the nickname.
        var blog = await db.Subsites.AsNoTracking().SingleOrDefaultAsync(s => s.Nickname == normalized, ct);
        if (blog is null && await BlogAddresses.FormerOwnerAsync(db, normalized, ct) is { } formerOwner)
        {
            blog = await db.Subsites.AsNoTracking().SingleOrDefaultAsync(s => s.Id == formerOwner, ct);
        }

        return await AnswerAsync(await ShownAsync(db, blog, ct), AccountOf(user), db, media, blocks, ct);
    }

    // A reader's view of any blog: a topic also names its owner (ADR-0082); a personal blog says whether the reader
    // blocked its owner (ADR-0091), so its page offers «Заблокировать» or «Разблокировать».
    // A guest gets of a hidden profile (ADR-0128) only what the card of a post shows: the name, the nickname, the avatar.
    private static async Task<Profile> ReadAsync(
        Subsite blog, Guid? viewer, BlogsDbContext db, IMediaLibrary media, IBlockList blocks, CancellationToken ct)
    {
        if (blog.HiddenProfile && viewer is null)
        {
            return await BareViewAsync(blog, viewer, media, ct) with { Description = null, Cover = null };
        }

        return await ViewAsync(blog, viewer, db, media, ct) with
        {
            Owner = await TopicOwnerAsync(blog, db, ct),
            Blocked = blog is { Type: SubsiteType.Personal, OwnerAccountId: { } owner }
                && viewer is { } reader
                && reader != owner
                && await blocks.IsBlockedAsync(reader, owner, ct),
        };
    }

    // The owner of a topic is shown by the owner's personal blog; a reader's request never creates that blog.
    private static async Task<ProfileOwner?> TopicOwnerAsync(Subsite blog, BlogsDbContext db, CancellationToken ct) =>
        blog is { Type: SubsiteType.Topic, OwnerAccountId: { } owner }
            ? await db.Subsites.AsNoTracking()
                .Where(s => s.Type == SubsiteType.Personal && s.OwnerAccountId == owner)
                .Select(s => new ProfileOwner(s.Id, s.Name, s.Nickname))
                .SingleOrDefaultAsync(ct)
            : null;

    internal static async Task<Profile> ViewAsync(
        Subsite blog, Guid? viewer, BlogsDbContext db, IMediaLibrary media, CancellationToken ct)
    {
        var numbers = await SubscriptionCounts.OfAsync(db, blog, viewer, ct);
        return await BareViewAsync(blog, viewer, media, ct) with
        {
            SubscriberCount = numbers.SubscriberCount,
            SubscriptionCount = numbers.SubscriptionCount,
            Subscribed = numbers.Subscribed,
            NotifyNewPosts = numbers.NotifyNewPosts,
        };
    }

    private static async Task<Profile> BareViewAsync(Subsite blog, Guid? viewer, IMediaLibrary media, CancellationToken ct)
    {
        var own = viewer is not null && blog.OwnerAccountId == viewer;
        return new(
            blog.Id,
            blog.Type == SubsiteType.Personal ? "personal" : "topic",
            blog.Name,
            blog.Nickname,
            blog.Description,
            own ? blog.CreatedAt : null,
            blog.AvatarMediaId,
            await AvatarUrlAsync(blog.AvatarMediaId, _avatar, media, ct),
            await AvatarSourcesAsync(blog.AvatarMediaId, media, ct),
            await CoverAsync(blog, media, ct),
            NicknameChangeableFrom: own && blog.Type == SubsiteType.Personal ? blog.NicknameChangeableFrom : null,
            AccountId: blog.Type == SubsiteType.Personal ? blog.OwnerAccountId : null,
            OnboardingPending: own && blog.OnboardingPending,
            Hidden: blog.HiddenProfile,
            Rules: blog.Type == SubsiteType.Topic ? blog.Rules : null,
            OpenGraphImage: await AvatarUrlAsync(blog.AvatarMediaId, _openGraph, media, ct),
            NoIndex: blog.NoIndex,
            Verified: blog.VerifiedAt is not null);
    }

    // A file that is no longer an image of the media library shows no cover rather than a broken picture.
    private static async Task<ProfileCover?> CoverAsync(Subsite blog, IMediaLibrary media, CancellationToken ct)
    {
        if (blog.CoverMediaId is not { } id
            || !(await media.ImageSourcesAsync([id], CoverSourceVariants, ct)).TryGetValue(id, out var sources))
        {
            return null;
        }

        var previews = await media.ImagePreviewsAsync([id], ct);
        return new ProfileCover(id, blog.CoverPosition, sources, previews.GetValueOrDefault(id));
    }

    // A file that is no longer an image of the media library shows no avatar rather than a broken picture.
    private static async Task<Uri?> AvatarUrlAsync(
        Guid? avatarId, ImageVariant variant, IMediaLibrary media, CancellationToken ct) =>
        avatarId is { } id && (await media.ImageUrlsAsync([id], variant, ct)).TryGetValue(id, out var url) ? url : null;

    private static async Task<IReadOnlyList<ImageSource>> AvatarSourcesAsync(
        Guid? avatarId, IMediaLibrary media, CancellationToken ct) =>
        avatarId is { } id && (await media.ImageSourcesAsync([id], AvatarSourceVariants, ct)).TryGetValue(id, out var sources)
            ? sources
            : [];

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    internal static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
