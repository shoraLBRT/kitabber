using System.Collections.Concurrent;
using System.Globalization;

namespace Platform.Modules.Media.Gifs;

/// <summary>
/// The GIF catalogue of tests and local runs (<c>Media:Gifs:Provider=Fake</c>, ADR-0162): it never touches the network.
/// It holds <see cref="Catalogue"/> on the made-up host <see cref="MediaHost"/>; a query finds the GIFs whose title holds
/// it, none for anything else, and the cursor is the offset of the next page. Every file is the same tiny GIF
/// (<see cref="GifBytes"/>). It records the calls, and <see cref="Failing"/> makes it fail like a provider that is down.
/// </summary>
public sealed class FakeGifProvider : IGifProvider
{
    public const string MediaHost = "media.gifs.test";

    private static readonly string[] _titles =
    [
        "Кот машет лапой", "Собака улыбается", "Аплодисменты", "Танец радости", "Кот удивлён", "Ура!",
        "Спасибо", "Привет", "Фейерверк", "Кот спит",
    ];

    private readonly ConcurrentQueue<(string? Query, string? Cursor)> _searches = new();
    private int _downloads;

    /// <summary>A GIF89a of one transparent pixel.</summary>
    public static byte[] GifBytes { get; } =
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00,
        0x00, 0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
        0x00, 0x02, 0x02, 0x44, 0x01, 0x00, 0x3B,
    ];

    /// <summary>Thirty GIFs: <c>fake-1</c> … <c>fake-30</c>, their titles going round <see cref="_titles"/>.</summary>
    public static IReadOnlyList<GifItem> Catalogue { get; } = Enumerable.Range(1, 30).Select(n =>
    {
        var id = string.Create(CultureInfo.InvariantCulture, $"fake-{n}");
        return new GifItem(
            id,
            $"{_titles[(n - 1) % _titles.Length]} {n}",
            new Uri($"https://{MediaHost}/{id}/tiny.gif"),
            new Uri($"https://{MediaHost}/{id}/full.gif"),
            480,
            270);
    }).ToList();

    /// <summary>When true every call fails, as when the provider is down.</summary>
    public bool Failing { get; set; }

    /// <summary>The searches asked, in order; a null query is the trending GIFs.</summary>
    public IReadOnlyList<(string? Query, string? Cursor)> Searches => [.. _searches];

    /// <summary>How many files were downloaded: previews and picked GIFs.</summary>
    public int Downloads => Volatile.Read(ref _downloads);

    public void Clear()
    {
        Failing = false;
        _searches.Clear();
        Interlocked.Exchange(ref _downloads, 0);
    }

    public Task<GifPage?> SearchAsync(string? query, string? cursor, int limit, CancellationToken ct)
    {
        _searches.Enqueue((query, cursor));
        if (Failing)
        {
            return Task.FromResult<GifPage?>(null);
        }

        var found = string.IsNullOrWhiteSpace(query)
            ? Catalogue
            : Catalogue.Where(g => g.Title.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        var offset = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var from) ? from : 0;
        var page = found.Skip(offset).Take(limit).ToList();
        var next = offset + page.Count < found.Count ? (offset + page.Count).ToString(CultureInfo.InvariantCulture) : null;
        return Task.FromResult<GifPage?>(new GifPage(page, next));
    }

    public bool IsMediaUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.Scheme == Uri.UriSchemeHttps && url.IdnHost.Equals(MediaHost, StringComparison.OrdinalIgnoreCase);
    }

    public Task<byte[]?> DownloadAsync(Uri url, int cap, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        Interlocked.Increment(ref _downloads);
        var known = Catalogue.Any(g => g.Preview == url || g.Original == url);
        return Task.FromResult(Failing || !known || GifBytes.Length > cap ? null : GifBytes);
    }
}
