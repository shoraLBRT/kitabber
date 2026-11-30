using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor;

/// <summary>
/// <c>/api/v1/editor</c> (FR-EDITOR, ADR-0023): the editor checks a document against the server's block schemas
/// before it saves or publishes, and gets back the cleaned document the server would store.
/// </summary>
public sealed class EditorEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        var editor = v1.MapGroup("/editor").RequireAuthorization().WithTags("Editor");
        editor.MapPost("/documents/validation", Validate)
            .AllowedWhileRestricted("Validating a document stores nothing.")
            .Produces<JsonObject>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ValidateEditorDocument")
            .WithSummary("Checks a post document against the block schemas and returns it cleaned");
        editor.MapGet("/embeds", Recognize)
            .Produces<EmbedLink>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("RecognizeEmbed")
            .WithDescription("url is an absolute http(s) link of at most 2048 characters without a user name. A link " +
                "of YouTube, RuTube, VK Video, a public Telegram channel's post or Vimeo gives the service, the " +
                "content's id and the canonical link the «Эмбед» block keeps; any other link is embed_unsupported " +
                "and becomes a link card. Nothing is fetched: the answer comes from the allow list in code.")
            .WithSummary("Recognises a link of the embed allow list for the «Эмбед» block");
    }

    public const string UnsupportedCode = "embed_unsupported";

    // E05-14, ADR-0140: the editor turns a pasted link into an embed only when the server recognises it.
    private static IResult Recognize(string? url)
    {
        if (EmbedLinks.ParseLink(url) is null)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["url"] = ["An absolute http(s) link without a user name, of at most 2048 characters."],
            });
        }

        return EmbedLinks.Recognize(url) is { } link
            ? TypedResults.Ok(link)
            : ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, UnsupportedCode, "The link cannot be embedded");
    }

    private static IResult Validate(JsonElement document, IBlockDocumentValidator validator)
    {
        var result = validator.Validate(document);
        if (result.IsValid)
        {
            return TypedResults.Ok(result.Document);
        }

        var errors = result.Errors
            .GroupBy(e => e.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray(), StringComparer.Ordinal);
        return ApiProblems.Validation(errors, "The document does not match the block schemas.");
    }
}
