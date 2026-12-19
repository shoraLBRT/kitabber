using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Preferences;

/// <summary>The section «Основные» of the settings.</summary>
/// <param name="Theme">The colour theme: <c>system</c>, <c>light</c> or <c>dark</c>.</param>
/// <param name="ReadingFont">The font of the text of posts: <c>sans</c> or <c>serif</c> (E02-09, ADR-0230).</param>
/// <param name="ReadingSize">
/// The size of the text of posts: <c>small</c>, <c>medium</c>, <c>large</c> or <c>xlarge</c> (E02-09, ADR-0230).
/// </param>
public sealed record GeneralPreferencesView(string Theme, string ReadingFont, string ReadingSize);

/// <summary>The section «Ленты» of the settings (E08-07, ADR-0106; E08-13, ADR-0110).</summary>
/// <param name="FreshMinRating">
/// The rating filter of «Свежее»: the lowest rating shown (<c>-10</c>, <c>5</c> or <c>10</c>), or <c>null</c> for
/// every post.
/// </param>
/// <param name="HomeFeed">The feed the home page opens: <c>popular</c>, <c>fresh</c> or <c>my</c>.</param>
/// <param name="AutoplayVideo">Whether videos in a feed start playing without sound.</param>
/// <param name="HideViewed">Whether the posts the person opened are left out of the feeds (E08-10, ADR-0195).</param>
/// <param name="MyFeedSort">The order of «Моя лента»: <c>date</c> or <c>popular</c> (E08-04a, ADR-0089).</param>
public sealed record FeedPreferencesView(
    int? FreshMinRating, string HomeFeed, bool AutoplayVideo, bool HideViewed, string MyFeedSort);

/// <summary>The section «Сообщения» of the settings (E13-08, ADR-0204).</summary>
/// <param name="Incoming">
/// Who may write to the account: <c>everyone</c>, <c>subscriptions</c> (the people it follows) or <c>nobody</c>.
/// </param>
public sealed record MessagePreferencesView(string Incoming);

/// <summary>The settings of the signed-in account that every device applies (ADR-0070).</summary>
/// <param name="General">The section «Основные».</param>
/// <param name="Feeds">The section «Ленты».</param>
/// <param name="Messages">The section «Сообщения».</param>
public sealed record PreferencesView(
    GeneralPreferencesView General, FeedPreferencesView Feeds, MessagePreferencesView Messages);

/// <summary>A new choice in the section «Сообщения» (E13-08, ADR-0204).</summary>
/// <param name="Incoming">Who may write: <c>everyone</c>, <c>subscriptions</c> or <c>nobody</c>.</param>
public sealed record MessagePreferencesInput(string? Incoming);

/// <summary>
/// A new choice in the section «Основные»: at least one of the settings; those left out keep their saved values, so the
/// theme switch of the menu changes only the theme (ADR-0230).
/// </summary>
/// <param name="Theme">The colour theme: <c>system</c>, <c>light</c> or <c>dark</c>; left out, the saved one stays.</param>
/// <param name="ReadingFont">
/// The font of the text of posts: <c>sans</c> or <c>serif</c>; left out, the saved one stays.
/// </param>
/// <param name="ReadingSize">
/// The size of the text of posts: <c>small</c>, <c>medium</c>, <c>large</c> or <c>xlarge</c>; left out, the saved one
/// stays.
/// </param>
public sealed record GeneralPreferencesInput(
    string? Theme = null, string? ReadingFont = null, string? ReadingSize = null);

/// <summary>
/// A new choice in the section «Ленты» (ADR-0110). The rating filter is always taken (<c>null</c> is «все»); the home
/// feed, the autoplay and the hiding of viewed posts keep their saved values when left out, so the feed's own filter sends only its choice.
/// </summary>
/// <param name="FreshMinRating">
/// The rating filter of «Свежее»: <c>-10</c>, <c>5</c>, <c>10</c>, or <c>null</c> for every post.
/// </param>
/// <param name="HomeFeed">
/// The feed the home page opens: <c>popular</c>, <c>fresh</c> or <c>my</c>; left out, the saved one stays.
/// </param>
/// <param name="AutoplayVideo">Whether videos in a feed start playing without sound; left out, the saved one stays.</param>
/// <param name="HideViewed">
/// Whether the posts the person opened are left out of the feeds (ADR-0195); left out, the saved one stays.
/// </param>
public sealed record FeedPreferencesInput(
    int? FreshMinRating, string? HomeFeed = null, bool? AutoplayVideo = null, bool? HideViewed = null);

/// <summary>A new order of «Моя лента» (E08-04a, ADR-0089), chosen on the feed itself.</summary>
/// <param name="Sort"><c>date</c> or <c>popular</c>.</param>
public sealed record MyFeedPreferencesInput(string? Sort);

/// <summary>
/// The settings of the signed-in account (E04-08, ADR-0070): read on every device and changed by section. An account
/// that never changed anything gets the defaults. Any signed-in account may change its own settings; no one reads or
/// changes another's.
/// </summary>
public sealed class PreferenceEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        var own = v1.MapGroup("/preferences").WithTags("Preferences").RequireAuthorization();
        own.MapGet("/me", GetAsync)
            .Produces<PreferencesView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnPreferences")
            .WithSummary("The settings of the signed-in account, or the defaults when it never changed them");
        own.MapPut("/me/general", PutGeneralAsync)
            .AllowedWhileRestricted("Preferences are the account's own settings.")
            .Produces<PreferencesView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("PutOwnGeneralPreferences")
            .WithSummary("Changes the section «Основные» of the signed-in account's settings");
        own.MapPut("/me/feeds", PutFeedsAsync)
            .AllowedWhileRestricted("Preferences are the account's own settings.")
            .Produces<PreferencesView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("PutOwnFeedPreferences")
            .WithSummary("Changes the section «Ленты» of the signed-in account's settings");
        own.MapPut("/me/feeds/my", PutMyFeedAsync)
            .AllowedWhileRestricted("Preferences are the account's own settings.")
            .Produces<PreferencesView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("PutOwnMyFeedPreferences")
            .WithSummary("Remembers the order of «Моя лента»; the other settings of the feeds stay");
        own.MapPut("/me/messages", PutMessagesAsync)
            .AllowedWhileRestricted("Preferences are the account's own settings.")
            .Produces<PreferencesView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("PutOwnMessagePreferences")
            .WithSummary("Changes the section «Сообщения» of the signed-in account's settings: who may write to it");
    }

    private static async Task<IResult> GetAsync(ClaimsPrincipal user, PreferencesDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var saved = await db.AccountPreferences.AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == account, ct);
        return TypedResults.Ok(View(saved ?? AccountPreferences.For(account)));
    }

    private static async Task<IResult> PutGeneralAsync(
        GeneralPreferencesInput input,
        ClaimsPrincipal user,
        PreferencesDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        var theme = PreferenceRules.ParseTheme(input.Theme);
        // A request that names no setting is refused as one without a theme, as it was before the others came.
        if (theme is null && (input.Theme is not null || input is { ReadingFont: null, ReadingSize: null }))
        {
            errors["theme"] = ["Тема — system, light или dark."];
        }

        var font = PreferenceRules.ParseReadingFont(input.ReadingFont);
        if (input.ReadingFont is not null && font is null)
        {
            errors["readingFont"] = ["Шрифт чтения — sans или serif."];
        }

        var size = PreferenceRules.ParseReadingSize(input.ReadingSize);
        if (input.ReadingSize is not null && size is null)
        {
            errors["readingSize"] = ["Размер текста — small, medium, large или xlarge."];
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        return await SaveAsync(
            account,
            saved =>
            {
                saved.Theme = theme ?? saved.Theme;
                saved.ReadingFont = font ?? saved.ReadingFont;
                saved.ReadingSize = size ?? saved.ReadingSize;
            },
            db,
            time,
            ct);
    }

    private static async Task<IResult> PutFeedsAsync(
        FeedPreferencesInput input,
        ClaimsPrincipal user,
        PreferencesDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        if (!FreshFeedRating.IsAllowed(input.FreshMinRating))
        {
            errors["freshMinRating"] = ["Порог рейтинга — все, −10, 5 или 10."];
        }

        var home = PreferenceRules.ParseHomeFeed(input.HomeFeed);
        if (input.HomeFeed is not null && home is null)
        {
            errors["homeFeed"] = ["Главная лента — popular, fresh или my."];
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        return await SaveAsync(
            account,
            saved =>
            {
                saved.FreshMinRating = input.FreshMinRating;
                saved.HomeFeed = home ?? saved.HomeFeed;
                saved.AutoplayVideo = input.AutoplayVideo ?? saved.AutoplayVideo;
                saved.HideViewed = input.HideViewed ?? saved.HideViewed;
            },
            db,
            time,
            ct);
    }

    private static async Task<IResult> PutMyFeedAsync(
        MyFeedPreferencesInput input,
        ClaimsPrincipal user,
        PreferencesDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (MyFeedSorts.Parse(input.Sort) is not { } sort)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["sort"] = ["Сортировка «Моей ленты» — date или popular."],
            });
        }

        return await SaveAsync(account, saved => saved.MyFeedSort = sort, db, time, ct);
    }

    private static async Task<IResult> PutMessagesAsync(
        MessagePreferencesInput input,
        ClaimsPrincipal user,
        PreferencesDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (PreferenceRules.ParseIncomingMessages(input.Incoming) is not { } incoming)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["incoming"] = ["Кто может писать — everyone, subscriptions или nobody."],
            });
        }

        return await SaveAsync(account, saved => saved.IncomingMessages = incoming, db, time, ct);
    }

    private static async Task<IResult> SaveAsync(
        Guid account,
        Action<AccountPreferences> change,
        PreferencesDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        // Two devices saving at the same moment: the insert that loses becomes an update of the row the other wrote.
        for (var attempt = 0; ; attempt++)
        {
            var saved = await db.AccountPreferences.SingleOrDefaultAsync(p => p.AccountId == account, ct);
            if (saved is null)
            {
                saved = AccountPreferences.For(account);
                db.AccountPreferences.Add(saved);
            }

            change(saved);
            saved.UpdatedAt = time.GetUtcNow();
            try
            {
                await db.SaveChangesAsync(ct);
                return TypedResults.Ok(View(saved));
            }
            catch (DbUpdateException e) when (attempt == 0 && e.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
            })
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static PreferencesView View(AccountPreferences preferences) =>
        new(
            new GeneralPreferencesView(
                PreferenceRules.NameOf(preferences.Theme),
                PreferenceRules.NameOf(preferences.ReadingFont),
                PreferenceRules.NameOf(preferences.ReadingSize)),
            new FeedPreferencesView(
                preferences.FreshMinRating,
                PreferenceRules.NameOf(preferences.HomeFeed),
                preferences.AutoplayVideo,
                preferences.HideViewed,
                MyFeedSorts.NameOf(preferences.MyFeedSort)),
            new MessagePreferencesView(PreferenceRules.NameOf(preferences.IncomingMessages)));

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
