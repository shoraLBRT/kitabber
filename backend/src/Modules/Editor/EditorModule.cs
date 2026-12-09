using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Http;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor;

/// <summary>Registers the Editor module: the block schemas, their validator and the editor endpoints (ADR-0023).</summary>
public static class EditorModule
{
    public static IServiceCollection AddEditorModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddEditorWorkers();
        services.AddApiEndpoints<EditorEndpoints>();
        return services;
    }

    /// <summary>
    /// The validator of block documents alone, for the workers host: the import of a channel checks the posts it makes
    /// as the API checks the author's (ADR-0241).
    /// </summary>
    public static IServiceCollection AddEditorWorkers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<InlineHtml>();
        services.TryAddSingleton<IBlockDocumentValidator>(sp =>
            new BlockDocumentValidator(BlockSchemas.All(sp.GetRequiredService<InlineHtml>())));
        return services;
    }
}
