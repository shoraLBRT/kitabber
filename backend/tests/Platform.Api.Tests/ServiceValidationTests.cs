using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Platform.Testing.Api;

namespace Platform.Api.Tests;

/// <summary>
/// The API host starts under the container checks of the Development environment (#581): every registered service
/// resolves (ValidateOnBuild) and nothing scoped is resolved from the root provider (ValidateScopes). The other tests
/// run in the Test environment, where neither check is on.
/// </summary>
public sealed class ServiceValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ApiStartsWithTheContainerChecksOfDevelopment()
    {
        await using var api = new PlatformApiFactory().WithWebHostBuilder(builder =>
            builder.UseDefaultServiceProvider(options =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            }));
        using var client = api.CreateClient();

        using var response = await client.GetAsync(ApiObservability.LivePath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
