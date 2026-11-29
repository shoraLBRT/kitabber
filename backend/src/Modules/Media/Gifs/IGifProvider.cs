namespace Platform.Modules.Media.Gifs;

/// <summary>
/// One GIF of the provider's catalogue (ADR-0162): its id there, a description, the small preview the picker shows and
/// the GIF itself, with the size of the latter in pixels. Both addresses are on the provider's own media host.
/// </summary>
public sealed record GifItem(string Id, string Title, Uri Preview, Uri Original, int Width, int Height)
{
    public const int MaxIdLength = 64;
    public const int MaxTitleLength = 200;

    /// <summary>An id of letters, digits, <c>-</c> and <c>_</c>, at most <see cref="MaxIdLength"/> long.</summary>
    public static bool IsValidId(string? id) =>
        id is { Length: > 0 and <= MaxIdLength } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>A description cut to <see cref="MaxTitleLength"/>.</summary>
    public static string TitleOf(string? text)
    {
        var title = (text ?? string.Empty).Trim();
        return title.Length <= MaxTitleLength ? title : title[..MaxTitleLength];
    }
}

/// <summary>A page of the search: the GIFs and the cursor of the next page, none at the end.</summary>
public sealed record GifPage(IReadOnlyList<GifItem> Items, string? Next);

/// <summary>
/// The catalogue of GIFs (E06-11, ADR-0162). The real adapter (<see cref="TenorGifProvider"/>) asks Tenor with the
/// strict content filter; the fake (<see cref="FakeGifProvider"/>) answers tests and local runs without the network.
/// The browser never contacts the provider: the API passes the previews on and copies a picked GIF into the storage.
/// </summary>
public interface IGifProvider
{
    /// <summary>
    /// A page of GIFs for <paramref name="query"/>, or of the trending ones when it is null; null when the provider
    /// did not answer.
    /// </summary>
    Task<GifPage?> SearchAsync(string? query, string? cursor, int limit, CancellationToken ct);

    /// <summary>Whether <paramref name="url"/> is on the provider's media host: nothing else is ever downloaded.</summary>
    bool IsMediaUrl(Uri url);

    /// <summary>
    /// The bytes at <paramref name="url"/> of the provider's media host, at most <paramref name="cap"/>; null when the
    /// address is not the provider's, the answer failed or the file is longer.
    /// </summary>
    Task<byte[]?> DownloadAsync(Uri url, int cap, CancellationToken ct);
}
