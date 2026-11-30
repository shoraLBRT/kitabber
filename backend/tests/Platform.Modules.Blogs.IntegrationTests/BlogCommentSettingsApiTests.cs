using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E09-14 (FR-PROFILE, ADR-0166): the owner of a personal blog chooses who may comment on their new posts by default,
/// one of the three names a post has; an unknown name is refused and a guest is not let in.
/// </summary>
public sealed class BlogCommentSettingsApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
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
    public async Task TheOwnerChoosesTheDefaultAndKeepsIt()
    {
        var owner = Guid.CreateVersion7();

        using var before = await SendAsync(HttpMethod.Get, owner, null);
        using var saved = await SendAsync(HttpMethod.Put, owner, new { comments = "Subscribers" });
        using var after = await SendAsync(HttpMethod.Get, owner, null);

        Assert.Equal("everyone", await CommentsOf(before));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("subscribers", await CommentsOf(saved));
        Assert.Equal("subscribers", await CommentsOf(after));
    }

    [Fact]
    public async Task AnUnknownNameIsRefusedAndAGuestIsNotLetIn()
    {
        var owner = Guid.CreateVersion7();

        using var unknown = await SendAsync(HttpMethod.Put, owner, new { comments = "friends" });
        using var guest = await SendAsync(HttpMethod.Put, null, new { comments = "nobody" });
        using var guestRead = await SendAsync(HttpMethod.Get, null, null);
        using var after = await SendAsync(HttpMethod.Get, owner, null);

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        var problem = await unknown.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty("comments", out _));
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guestRead.StatusCode);
        Assert.Equal("everyone", await CommentsOf(after));
    }

    private static async Task<string?> CommentsOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("comments").GetString();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Guid? account, object? body)
    {
        using var request = new HttpRequestMessage(method, "/api/v1/profiles/me/comments");
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
