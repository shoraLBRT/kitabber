using System.Text.Json.Nodes;

namespace Platform.Telegram.Conversion;

/// <summary>
/// A file of the message already copied to the platform's storage (#223): the converter only refers to it by the id of
/// the upload. A file without a copy (too large, not copied yet) is named in the post's note with a link to the original.
/// </summary>
/// <param name="MediaId">The id of the upload in the Media module.</param>
/// <param name="Size">The size of the copy in bytes, shown on a file block.</param>
public sealed record TelegramStoredMedia(Guid MediaId, long Size);

/// <summary>What a message of a channel becomes (ADR-0239).</summary>
/// <param name="Title">The title of the post, or <c>null</c> for a short post without one.</param>
/// <param name="Document">
/// The post's document, <c>{"version", "blocks"}</c>, with block ids <c>tg-1</c>, <c>tg-2</c>, … in order: the same message
/// always gives the same document, so an edit without visible changes is seen as none. It is not yet cleaned: whoever
/// stores it passes it through the Editor's validator first, as any document.
/// </param>
public sealed record TelegramPostContent(string? Title, JsonObject Document);
