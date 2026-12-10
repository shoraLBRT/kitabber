using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// Builds a Telegram Desktop export of a channel as the author zips it (E19-08, ADR-0253): the folder
/// <c>ChatExport_…</c> with <c>result.json</c> and the files the messages name.
/// </summary>
internal static class TelegramExportArchive
{
    public const string Folder = "ChatExport_2026-12-10/";

    /// <summary>A 1×1 PNG.</summary>
    public static readonly byte[] Picture = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary><c>result.json</c> of the channel with the bare id <paramref name="id"/>.</summary>
    public static JsonObject Channel(long id, params JsonObject[] messages) => new()
    {
        ["name"] = "Записки садовника",
        ["type"] = "private_channel",
        ["id"] = id,
        ["messages"] = new JsonArray([.. messages]),
    };

    /// <summary>A post of the channel sent at <paramref name="sentAt"/>, its text as plain pieces.</summary>
    public static JsonObject Message(int id, DateTimeOffset sentAt, string text = "") => new()
    {
        ["id"] = id,
        ["type"] = "message",
        ["date"] = sentAt.UtcDateTime.ToString("s", System.Globalization.CultureInfo.InvariantCulture),
        ["date_unixtime"] = sentAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["from"] = "Записки садовника",
        ["from_id"] = $"channel{id}",
        ["text"] = text,
        ["text_entities"] = new JsonArray(text.Length == 0 ? [] : [new JsonObject { ["type"] = "plain", ["text"] = text }]),
    };

    /// <summary>The zip of the export: <c>result.json</c> in <see cref="Folder"/>, and the files by their names as given.</summary>
    public static byte[] Zip(JsonObject result, IReadOnlyDictionary<string, byte[]>? files = null, string folder = Folder)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, folder + "result.json", System.Text.Encoding.UTF8.GetBytes(result.ToJsonString()));
            foreach (var (name, content) in files ?? new Dictionary<string, byte[]>())
            {
                Write(zip, name, content);
            }
        }

        return buffer.ToArray();
    }

    private static void Write(ZipArchive zip, string name, byte[] content)
    {
        using var entry = zip.CreateEntry(name).Open();
        entry.Write(content);
    }
}
