using System.Text.Json.Nodes;
using Platform.Modules.Polls.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The poll blocks of a post (E05-16, ADR-0146). The poll and option ids of a <c>poll</c> block are the server's, never
/// what the client sent: on every save the Polls module makes the blocks the post's polls, and each block gets the ids
/// it gives back. A poll someone voted in stays as it is, so a change to it is a validation error of its block.
/// </summary>
public static class PostPollBlocks
{
    /// <summary>
    /// Saves the polls of the cleaned <paramref name="document"/> of the post <paramref name="postId"/> and writes their
    /// ids into it; the errors by the path of the block, empty when saved.
    /// </summary>
    public static async Task<IDictionary<string, string[]>> SaveAsync(
        JsonObject document, Guid postId, Guid authorAccountId, IPostPolls polls, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(polls);
        var blocks = new List<(int Index, JsonObject Data)>();
        if (document["blocks"] is JsonArray all)
        {
            for (var i = 0; i < all.Count; i++)
            {
                if (all[i] is JsonObject block && block["type"]?.GetValue<string>() == "poll"
                    && block["data"] is JsonObject data)
                {
                    blocks.Add((i, data));
                }
            }
        }

        var drafts = blocks.Select(b => Draft(b.Data)).ToList();
        var result = await polls.SaveAsync(postId, authorAccountId, drafts, cancellationToken);
        if (!result.IsSaved)
        {
            return result.Errors.ToDictionary(
                e => e.Key < blocks.Count ? $"body.blocks[{blocks[e.Key].Index}].data" : "body.blocks",
                e => new[] { e.Value },
                StringComparer.Ordinal);
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            var data = blocks[i].Data;
            var saved = result.Polls[i];
            data["poll"] = saved.Id.ToString("D");
            var options = data["options"]!.AsArray();
            for (var j = 0; j < options.Count; j++)
            {
                options[j]!["id"] = saved.OptionIds[j].ToString("D");
            }
        }

        return new Dictionary<string, string[]>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Makes every poll block of <paramref name="version"/> that names a poll the post has now (<paramref name="current"/>)
    /// that poll as it is now (E07-09, ADR-0156): a rollback brings the text back, never the options of a poll, so a poll
    /// someone voted in is not touched. A poll of the version the post no longer has comes back as a new poll.
    /// </summary>
    public static void KeepCurrent(JsonObject version, JsonObject current)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(current);
        var now = PollData(current)
            .Where(d => IdOf(d["poll"]) is not null)
            .GroupBy(d => IdOf(d["poll"])!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        if (version["blocks"] is not JsonArray blocks)
        {
            return;
        }

        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (block["type"]?.GetValue<string>() == "poll" && block["data"] is JsonObject data
                && IdOf(data["poll"]) is { } id && now.TryGetValue(id, out var kept))
            {
                block["data"] = kept.DeepClone();
            }
        }
    }

    /// <summary>The ids of the polls of a stored document (ADR-0146).</summary>
    public static IReadOnlySet<Guid> PollIds(JsonObject document) =>
        PollData(document).Select(d => IdOf(d["poll"])).OfType<Guid>().ToHashSet();

    private static IEnumerable<JsonObject> PollData(JsonObject document) =>
        document["blocks"] is JsonArray blocks
            ? blocks.OfType<JsonObject>()
                .Where(b => b["type"]?.GetValue<string>() == "poll")
                .Select(b => b["data"]).OfType<JsonObject>()
            : [];

    // The block as the Polls module reads it; the schema made every field present and in canonical form (ADR-0023).
    private static PollDraft Draft(JsonObject data) => new(
        IdOf(data["poll"]),
        data["question"]!.GetValue<string>(),
        [.. data["options"]!.AsArray().OfType<JsonObject>().Select(o => new PollOptionDraft(IdOf(o["id"]), o["text"]!.GetValue<string>()))],
        data["anonymous"]!.GetValue<bool>(),
        data["multiple"]!.GetValue<bool>());

    private static Guid? IdOf(JsonNode? value) =>
        Guid.TryParseExact(value?.GetValue<string>(), "D", out var id) ? id : null;
}
