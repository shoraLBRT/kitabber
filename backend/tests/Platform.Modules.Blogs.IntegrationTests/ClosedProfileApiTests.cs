using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs.Profiles;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E03-11 (FR-AUTH, ADR-0180): the profile of a frozen account is closed to everyone but its owner, by its identifier,
/// its nickname and its account; the profile of an erased account is gone for everyone.
/// </summary>
public sealed class ClosedProfileApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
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
    public async Task AFrozenProfileIsShownOnlyToItsOwner()
    {
        var blog = Blog();
        var nickname = blog.Nickname;
        blog.Freeze(api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(blog);
        var owner = blog.OwnerAccountId!.Value;

        foreach (var path in Paths(blog.Id, nickname!, owner))
        {
            Assert.Equal((HttpStatusCode.NotFound, ProfileEndpoints.ProfileFrozenCode), await GetAsync(path, null));
            Assert.Equal(
                (HttpStatusCode.NotFound, ProfileEndpoints.ProfileFrozenCode), await GetAsync(path, Guid.CreateVersion7()));
            Assert.Equal((HttpStatusCode.OK, (string?)null), await GetAsync(path, owner));
        }
    }

    [Fact]
    public async Task AnErasedProfileIsGoneForEveryone()
    {
        var blog = Blog();
        blog.Erase(api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(blog);
        var owner = blog.OwnerAccountId!.Value;

        Assert.Null(blog.Name);
        Assert.Null(blog.Nickname);
        Assert.Equal(
            (HttpStatusCode.NotFound, ProfileEndpoints.ProfileDeletedCode), await GetAsync($"/api/v1/profiles/{blog.Id}", null));
        Assert.Equal(
            (HttpStatusCode.NotFound, ProfileEndpoints.ProfileDeletedCode),
            await GetAsync($"/api/v1/profiles/by-account/{owner}", owner));
    }

    [Fact]
    public async Task AnUnfrozenProfileIsShownAgain()
    {
        var blog = Blog();
        var at = api.Time.GetUtcNow();
        blog.Freeze(at);
        blog.Unfreeze(at.AddSeconds(1));
        // An older freeze that came late changes nothing.
        blog.Freeze(at.AddMilliseconds(500));
        await api.SaveAsync<BlogsDbContext>(blog);

        Assert.Equal((HttpStatusCode.OK, (string?)null), await GetAsync($"/api/v1/profiles/{blog.Id}", null));
    }

    private static string[] Paths(Guid blogId, string nickname, Guid owner) =>
    [
        $"/api/v1/profiles/{blogId}",
        $"/api/v1/profiles/by-nickname/{nickname}",
        $"/api/v1/profiles/by-account/{owner}",
    ];

    private Subsite Blog()
    {
        var blog = Subsite.CreatePersonal(Guid.CreateVersion7(), api.Time.GetUtcNow());
        blog.Rename("Замороженный");
        blog.SetNickname($"frz{Guid.NewGuid():N}"[..20]);
        return blog;
    }

    private async Task<(HttpStatusCode Status, string? Code)> GetAsync(string path, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await _client.SendAsync(request, Ct);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return (response.StatusCode, null);
        }

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (response.StatusCode, body.GetProperty("code").GetString());
    }
}
