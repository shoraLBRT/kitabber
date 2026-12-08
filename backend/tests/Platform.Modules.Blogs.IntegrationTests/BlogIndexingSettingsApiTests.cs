using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// #586 (spec.md §6, ADR-0228): the owner of a personal blog closes it to search engines and opens it again; the blog says
/// so to everyone who reads it and keeps nothing from them, and a guest is not let in.
/// </summary>
public sealed class BlogIndexingSettingsApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private const string _settings = "/api/v1/profiles/me/indexing";

    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheOwnerClosesTheBlogToSearchEnginesAndOpensItAgain()
    {
        var owner = Guid.CreateVersion7();

        using var before = await SendAsync(HttpMethod.Get, _settings, owner);
        using var closed = await SendAsync(HttpMethod.Put, _settings, owner, new { noIndex = true });
        using var after = await SendAsync(HttpMethod.Get, _settings, owner);
        using var guest = await SendAsync(HttpMethod.Get, $"/api/v1/profiles/by-account/{owner}", null);
        using var opened = await SendAsync(HttpMethod.Put, _settings, owner, new { noIndex = false });

        Assert.False(await NoIndexOf(before));
        Assert.True(await NoIndexOf(closed));
        Assert.True(await NoIndexOf(after));
        var seen = await guest.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(seen.GetProperty("noIndex").GetBoolean());
        Assert.False(seen.GetProperty("hidden").GetBoolean());
        Assert.False(await NoIndexOf(opened));
    }

    [Fact]
    public async Task AGuestHasNoSuchSetting()
    {
        using var read = await SendAsync(HttpMethod.Get, _settings, null);
        using var write = await SendAsync(HttpMethod.Put, _settings, null, new { noIndex = true });

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
    }

    private static async Task<bool> NoIndexOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("noIndex").GetBoolean();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
