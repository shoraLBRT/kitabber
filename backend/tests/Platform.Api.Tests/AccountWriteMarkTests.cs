using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Testing.Api;

namespace Platform.Api.Tests;

/// <summary>
/// A ban is enforced only on the endpoints marked <see cref="AccountWrites.RequiresUnrestrictedAccount"/> (E15-05,
/// ADR-0171). So that a new write endpoint cannot forget the mark, every authenticated POST, PUT, PATCH or DELETE
/// endpoint of the app carries it or the explicit exemption <see cref="AccountWrites.AllowedWhileRestricted"/> with a
/// reason.
/// </summary>
public sealed class AccountWriteMarkTests
{
    private static readonly HashSet<string> _writeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete,
    };

    [Fact]
    public void EveryAuthenticatedWriteEndpointIsMarkedForBans()
    {
        using var factory = new PlatformApiFactory();
        using var client = factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

        var writes = endpoints.Where(IsAuthenticatedWrite).ToList();
        var unmarked = writes
            .Where(e => e.Metadata.GetMetadata<AccountWriteMetadata>() is null
                && e.Metadata.GetMetadata<AllowedWhileRestrictedMetadata>() is null)
            .Select(Describe)
            .ToList();
        var blankReasons = writes
            .Where(e => e.Metadata.GetMetadata<AllowedWhileRestrictedMetadata>() is { } allowed
                && string.IsNullOrWhiteSpace(allowed.Reason))
            .Select(Describe)
            .ToList();
        var both = writes
            .Where(e => e.Metadata.GetMetadata<AccountWriteMetadata>() is not null
                && e.Metadata.GetMetadata<AllowedWhileRestrictedMetadata>() is not null)
            .Select(Describe)
            .ToList();

        Assert.NotEmpty(writes);
        Assert.True(unmarked.Count == 0,
            "Write endpoints with neither RequiresUnrestrictedAccount nor AllowedWhileRestricted:\n"
            + string.Join('\n', unmarked));
        Assert.True(blankReasons.Count == 0, "AllowedWhileRestricted without a reason:\n" + string.Join('\n', blankReasons));
        Assert.True(both.Count == 0, "Both marks at once:\n" + string.Join('\n', both));
    }

    [Fact]
    public void AnExemptionNeedsAReason() =>
        Assert.ThrowsAny<ArgumentException>(() => new ConventionBuilderStub().AllowedWhileRestricted(" "));

    private static bool IsAuthenticatedWrite(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Any(_writeMethods.Contains) == true
        && endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0
        && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null;

    private static string Describe(RouteEndpoint endpoint) =>
        $"{string.Join(',', endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods)} {endpoint.RoutePattern.RawText}";

    private sealed class ConventionBuilderStub : Microsoft.AspNetCore.Builder.IEndpointConventionBuilder
    {
        public void Add(Action<Microsoft.AspNetCore.Builder.EndpointBuilder> convention)
        {
        }
    }
}
