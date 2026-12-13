using System.Net;
using Platform.Http;
using Platform.Testing.Api;

namespace Platform.Api.Tests;

/// <summary>Every API answer carries the security headers, errors included (E17-06, ADR-0263).</summary>
public sealed class SecurityHeadersTests : IClassFixture<ProblemDetailsTests.Host>
{
    private readonly HttpClient _client;

    public SecurityHeadersTests(ProblemDetailsTests.Host host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _client = host.CreateClient();
    }

    [Theory]
    [InlineData("/api/v1/test/items", HttpStatusCode.OK)]
    [InlineData("/api/v1/no-such-thing", HttpStatusCode.NotFound)]
    [InlineData("/api/v1/test/crash", HttpStatusCode.InternalServerError)]
    [InlineData("/api/v1/test/admin", HttpStatusCode.Unauthorized)]
    public async Task AnApiAnswerCarriesTheHeaders(string path, HttpStatusCode status)
    {
        using var response = await _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Single(response, "X-Frame-Options"));
        Assert.Equal("no-referrer", Single(response, "Referrer-Policy"));
        Assert.Equal(SecurityHeaders.ApiContentSecurityPolicy, Single(response, "Content-Security-Policy"));
    }

    [Fact]
    public async Task AnAnswerOutsideTheApiKeepsTheBasicHeaders()
    {
        using var response = await _client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.False(response.Headers.Contains("Content-Security-Policy")
            || response.Content.Headers.Contains("Content-Security-Policy"));
    }

    private static string Single(HttpResponseMessage response, string name) =>
        Assert.Single(response.Headers.TryGetValues(name, out var values) ? values
            : response.Content.Headers.TryGetValues(name, out var content) ? content : []);
}
