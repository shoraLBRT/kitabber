using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;

namespace Platform.Modules.FeatureFlags;

/// <summary>The flags a client gets when it loads (ADR-0125).</summary>
/// <param name="Flags">Every flag of the platform with its current value, by name.</param>
public sealed record FeatureFlagsResponse(IReadOnlyDictionary<string, bool> Flags);

/// <summary>
/// The flags for the clients (E01-14, ADR-0125): every flag with its current value. Reading needs no account — the
/// flags say which features are shown, not who may use them; the API still checks every action itself.
/// </summary>
public sealed class FeatureFlagEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/feature-flags", GetAllAsync)
            .WithTags("FeatureFlags")
            .Produces<FeatureFlagsResponse>()
            .WithName("GetFeatureFlags")
            .WithSummary("Every feature flag with its current value");
    }

    private static async Task<IResult> GetAllAsync(IFeatureFlags flags, CancellationToken cancellationToken) =>
        Results.Ok(new FeatureFlagsResponse(await flags.GetAllAsync(cancellationToken)));
}
