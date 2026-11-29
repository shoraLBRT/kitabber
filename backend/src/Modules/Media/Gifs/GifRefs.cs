using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Platform.Modules.Media.Gifs;

/// <summary>
/// The signed reference of a GIF (ADR-0162): what the search handed out — the GIF's id, title, both addresses and size
/// — with its expiry, as <c>base64url(json).base64url(HMAC-SHA256)</c>. The browser only passes it back: to see the
/// preview (<c>GET /api/v1/gifs/preview</c>), to pick the GIF or to keep it among the favourites, so the API never
/// downloads an address a caller made up. The key is derived from the provider's key, which every API instance shares;
/// a new key makes the references handed out before it invalid, and the search hands out new ones.
/// </summary>
public sealed class GifRefs(GifSettings settings, TimeProvider time)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly byte[] _key = SHA256.HashData(Encoding.UTF8.GetBytes(
        "platform.media.gifs.ref:" + (settings.ApiKey ?? settings.Provider.ToString())));

    public string Sign(GifItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var payload = new Payload(
            item.Id,
            item.Title,
            item.Preview.AbsoluteUri,
            item.Original.AbsoluteUri,
            item.Width,
            item.Height,
            (time.GetUtcNow() + GifSettings.RefLifetime).ToUnixTimeSeconds());
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, _json);
        return Base64Url.EncodeToString(body) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(_key, body));
    }

    /// <summary>The GIF of a reference this API signed and that has not expired; null for anything else.</summary>
    public GifItem? Read(string? reference)
    {
        if (reference is not { Length: > 0 and <= 4096 } || reference.Split('.') is not [var body64, var mac64])
        {
            return null;
        }

        try
        {
            var body = Base64Url.DecodeFromChars(body64);
            var mac = Base64Url.DecodeFromChars(mac64);
            if (!CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(_key, body))
                || JsonSerializer.Deserialize<Payload>(body, _json) is not { } payload
                || payload.Expires < time.GetUtcNow().ToUnixTimeSeconds()
                || !GifItem.IsValidId(payload.Id)
                || !Uri.TryCreate(payload.Preview, UriKind.Absolute, out var preview)
                || !Uri.TryCreate(payload.Original, UriKind.Absolute, out var original))
            {
                return null;
            }

            return new GifItem(
                payload.Id, GifItem.TitleOf(payload.Title), preview, original, Math.Max(1, payload.Width), Math.Max(1, payload.Height));
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private sealed record Payload(
        [property: JsonPropertyName("i")] string Id,
        [property: JsonPropertyName("t")] string Title,
        [property: JsonPropertyName("p")] string Preview,
        [property: JsonPropertyName("o")] string Original,
        [property: JsonPropertyName("w")] int Width,
        [property: JsonPropertyName("h")] int Height,
        [property: JsonPropertyName("e")] long Expires);
}
