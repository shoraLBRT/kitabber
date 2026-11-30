using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Npgsql;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.UrlImports;

namespace Platform.Modules.Media.Gifs;

/// <summary>Whether the GIF search is on: off without the provider's key (ADR-0162).</summary>
public sealed record GifStatus(bool Enabled);

/// <summary>
/// A GIF of the search or of the favourites. <c>ref</c> is the signed reference the browser passes back: to see the
/// preview at <c>GET /api/v1/gifs/preview?ref=</c>, to pick the GIF or to keep it.
/// </summary>
public sealed record GifView(string Ref, string Id, string Title, int Width, int Height, bool Favourite);

/// <summary>A page of GIFs and the cursor of the next one, none at the end.</summary>
public sealed record GifResults(IReadOnlyList<GifView> Items, string? Next);

/// <summary>The body of <c>POST /api/v1/gifs/pick</c> and <c>PUT /api/v1/gifs/favourites</c>.</summary>
/// <param name="Ref">The signed reference of a GIF from the search or the favourites.</param>
public sealed record GifRefInput(string? Ref);

/// <summary>
/// The GIF search and favourites (E06-11, ADR-0162). The provider (<see cref="IGifProvider"/>) is asked by the server
/// with its strict content filter; the browser never contacts it: it sees a preview through
/// <c>GET /gifs/preview</c>, and a picked GIF is copied into the storage as the caller's own upload, a picture like any
/// other. Without the provider's key every route but <c>GET /gifs/status</c> answers 404 <c>gifs_disabled</c>.
/// </summary>
public sealed class GifEndpoints : IApiEndpoints
{
    public const string DisabledCode = "gifs_disabled";
    public const string UnavailableCode = "gif_unavailable";
    public const string FavouritesFullCode = "gif_favourites_full";

    private const int _maxQueryLength = 100;
    private const int _maxCursorLength = 128;
    private static readonly TimeSpan _previewCacheLifetime = TimeSpan.FromHours(1);

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var gifs = v1.MapGroup("/gifs").WithTags("Media");
        gifs.MapGet("/status", (GifSettings settings) => TypedResults.Ok(new GifStatus(settings.Enabled)))
            .Produces<GifStatus>()
            .WithName("GetGifStatus")
            .WithSummary("Whether the GIF search is on; without the provider's key the «GIF» button is hidden");

        gifs.MapGet("/search", SearchAsync)
            .RequireAuthorization()
            .WithRateLimit(GifSettings.SearchPolicy)
            .Produces<GifResults>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("SearchGifs")
            .WithDescription("q is at most 100 characters; without it the answer is the trending GIFs. cursor is the " +
                "next of the previous page. The provider is asked with its strictest content filter.")
            .WithSummary("Search GIFs of the provider; a page of signed references with their size");

        gifs.MapGet("/preview", PreviewAsync)
            .WithRateLimit(GifSettings.PreviewPolicy)
            .Produces(StatusCodes.Status200OK, contentType: "image/gif")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("GetGifPreview")
            .WithDescription("ref is a signed reference from the search or the favourites, valid for a day. The server " +
                "streams the provider's small preview, at most Media:Gifs:MaxPreviewBytes, so the browser never " +
                "contacts the provider.")
            .WithSummary("The small preview of a GIF, passed on from the provider");

        gifs.MapPost("/pick", PickAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .WithRateLimit(UrlImportSettings.Policy)
            .Produces<UploadedMedia>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("PickGif")
            .WithDescription("The server downloads the GIF from the provider up to the image upload limit and keeps it " +
                "as the caller's upload; the answer is that of POST /api/v1/media.")
            .WithSummary("Pick a GIF: it is copied into the storage as the caller's own picture");

        gifs.MapGet("/favourites", FavouritesAsync)
            .RequireAuthorization()
            .Produces<GifResults>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetGifFavourites")
            .WithSummary("The caller's favourite GIFs, the newest first");

        gifs.MapPut("/favourites", AddFavouriteAsync)
            .AllowedWhileRestricted("Favourite GIFs are private to the account.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddGifFavourite")
            .WithDescription("Keeping a GIF that is already kept changes nothing. An account keeps at most " +
                "Media:Gifs:MaxFavourites GIFs (100 by default); one more is 409 gif_favourites_full.")
            .WithSummary("Keep a GIF among the caller's favourites");

        gifs.MapDelete("/favourites/{gifId}", RemoveFavouriteAsync)
            .AllowedWhileRestricted("Favourite GIFs are private to the account.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RemoveGifFavourite")
            .WithSummary("Remove a GIF from the caller's favourites; one that is not there changes nothing");
    }

    private static async Task<IResult> SearchAsync(
        string? q,
        string? cursor,
        ClaimsPrincipal user,
        GifSettings settings,
        IGifProvider provider,
        GifRefs refs,
        MediaDbContext db,
        CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (!settings.Enabled)
        {
            return Disabled();
        }

        var query = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        if (query is { Length: > _maxQueryLength } || cursor is { Length: > _maxCursorLength })
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                [query is { Length: > _maxQueryLength } ? "q" : "cursor"] = ["Запрос не длиннее 100 символов."],
            });
        }

        if (await provider.SearchAsync(query, string.IsNullOrEmpty(cursor) ? null : cursor, settings.PageSize, ct) is not { } page)
        {
            return ApiProblems.Problem(
                StatusCodes.Status422UnprocessableEntity, UnavailableCode, "The GIF provider did not answer", "Поиск GIF сейчас не отвечает.");
        }

        var ids = page.Items.Select(i => i.Id).ToList();
        var kept = (await db.GifFavourites.AsNoTracking()
            .Where(f => f.OwnerAccountId == accountId && ids.Contains(f.GifId))
            .Select(f => f.GifId)
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        return TypedResults.Ok(new GifResults(
            page.Items.Select(i => View(i, refs, kept.Contains(i.Id))).ToList(), page.Next));
    }

    private static async Task<IResult> PreviewAsync(
        string? @ref,
        HttpContext context,
        GifSettings settings,
        IGifProvider provider,
        GifRefs refs,
        IDistributedCache cache,
        CancellationToken ct)
    {
        if (!settings.Enabled)
        {
            return Disabled();
        }

        if (refs.Read(@ref) is not { } gif || !provider.IsMediaUrl(gif.Preview))
        {
            return ApiProblems.NotFound();
        }

        var key = "media:gif-preview:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gif.Preview.AbsoluteUri)));
        var bytes = await cache.GetAsync(key, ct);
        if (bytes is null)
        {
            bytes = await provider.DownloadAsync(gif.Preview, settings.MaxPreviewBytes, ct);
            if (bytes is null || FileFormats.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, FileFormats.HeaderLength))) is not { Kind: MediaKind.Image })
            {
                return ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, UnavailableCode, "The preview could not be read");
            }

            await cache.SetAsync(key, bytes, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = _previewCacheLifetime }, ct);
        }

        var format = FileFormats.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, FileFormats.HeaderLength)))!;
        // The reference is valid for a day; the browser keeps the picture as long, for this one reader only.
        context.Response.Headers.CacheControl = "private, max-age=86400, immutable";
        return TypedResults.Bytes(bytes, format.ContentType);
    }

    private static async Task<IResult> PickAsync(
        GifRefInput? input,
        ClaimsPrincipal user,
        GifSettings settings,
        IGifProvider provider,
        GifRefs refs,
        MediaUploads uploads,
        MediaLimits limits,
        CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (!settings.Enabled)
        {
            return Disabled();
        }

        if (refs.Read(input?.Ref) is not { } gif || !provider.IsMediaUrl(gif.Original))
        {
            return InvalidRef();
        }

        // One byte over the limit: the upload then refuses the file as too large, with its usual answer.
        var cap = (int)Math.Min(limits.Image + 1, Array.MaxLength);
        if (await provider.DownloadAsync(gif.Original, cap, ct) is not { } bytes)
        {
            return ApiProblems.Problem(
                StatusCodes.Status422UnprocessableEntity, UnavailableCode, "The GIF could not be downloaded", "Не удалось загрузить GIF.");
        }

        await using var content = new MemoryStream(bytes, writable: false);
        var result = await uploads.UploadAsync(accountId, gif.Id + ".gif", content, bytes.Length, ct);
        if (result.File is { } file)
        {
            return TypedResults.Created((string?)null, UploadEndpoints.View(file));
        }

        return result.Check.Refusal == UploadRefusal.TooLarge
            ? ApiProblems.Problem(
                StatusCodes.Status413PayloadTooLarge,
                UploadEndpoints.TooLargeCode,
                "Payload too large",
                string.Create(CultureInfo.InvariantCulture, $"GIF больше {UploadEndpoints.MegabytesOf(result.Check.Limit)} МБ — предела для изображений."))
            : ApiProblems.Problem(
                StatusCodes.Status415UnsupportedMediaType, UploadEndpoints.UnsupportedTypeCode, "Unsupported media type", "Это не картинка.");
    }

    private static async Task<IResult> FavouritesAsync(
        ClaimsPrincipal user, GifSettings settings, IGifProvider provider, GifRefs refs, MediaDbContext db, CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (!settings.Enabled)
        {
            return Disabled();
        }

        var favourites = await db.GifFavourites.AsNoTracking()
            .Where(f => f.OwnerAccountId == accountId)
            .OrderByDescending(f => f.AddedAt)
            .ThenByDescending(f => f.Id)
            .Take(settings.MaxFavourites)
            .ToListAsync(ct);

        // A favourite kept under another provider has addresses this one does not serve: it is not shown.
        var items = favourites
            .Select(f => new GifItem(f.GifId, f.Title, new Uri(f.PreviewUrl), new Uri(f.OriginalUrl), f.Width, f.Height))
            .Where(g => provider.IsMediaUrl(g.Preview) && provider.IsMediaUrl(g.Original))
            .Select(g => View(g, refs, favourite: true))
            .ToList();
        return TypedResults.Ok(new GifResults(items, null));
    }

    private static async Task<IResult> AddFavouriteAsync(
        GifRefInput? input,
        ClaimsPrincipal user,
        GifSettings settings,
        IGifProvider provider,
        GifRefs refs,
        MediaDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (!settings.Enabled)
        {
            return Disabled();
        }

        if (refs.Read(input?.Ref) is not { } gif || !provider.IsMediaUrl(gif.Preview) || !provider.IsMediaUrl(gif.Original))
        {
            return InvalidRef();
        }

        if (await db.GifFavourites.AnyAsync(f => f.OwnerAccountId == accountId && f.GifId == gif.Id, ct))
        {
            return TypedResults.NoContent();
        }

        if (await db.GifFavourites.CountAsync(f => f.OwnerAccountId == accountId, ct) >= settings.MaxFavourites)
        {
            return ApiProblems.Conflict(
                FavouritesFullCode,
                string.Create(CultureInfo.InvariantCulture, $"В избранном уже {settings.MaxFavourites} GIF — уберите какую-нибудь."));
        }

        var now = time.GetUtcNow();
        db.GifFavourites.Add(new GifFavourite
        {
            Id = Guid.CreateVersion7(now),
            OwnerAccountId = accountId,
            GifId = gif.Id,
            Title = gif.Title,
            PreviewUrl = gif.Preview.AbsoluteUri,
            OriginalUrl = gif.Original.AbsoluteUri,
            Width = gif.Width,
            Height = gif.Height,
            AddedAt = now,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: MediaDbContext.GifFavouriteIndex,
        })
        {
            // The same GIF kept at the same moment from another tab: it is kept, which is what was asked.
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> RemoveFavouriteAsync(
        string gifId, ClaimsPrincipal user, GifSettings settings, MediaDbContext db, CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (!settings.Enabled)
        {
            return Disabled();
        }

        await db.GifFavourites.Where(f => f.OwnerAccountId == accountId && f.GifId == gifId).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    private static GifView View(GifItem gif, GifRefs refs, bool favourite) =>
        new(refs.Sign(gif), gif.Id, gif.Title, gif.Width, gif.Height, favourite);

    private static IResult Disabled() =>
        ApiProblems.NotFound(DisabledCode, "Поиск GIF выключен: у сервера нет ключа поставщика.");

    private static IResult InvalidRef() => ApiProblems.Validation(new Dictionary<string, string[]>
    {
        ["ref"] = ["Ссылка на GIF устарела: найдите её заново."],
    });
}
