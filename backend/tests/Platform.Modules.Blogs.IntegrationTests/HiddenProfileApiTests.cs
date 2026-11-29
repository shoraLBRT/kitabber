using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs.Profiles;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E04-10 (FR-PROFILE, ADR-0128): the owner hides the profile and chooses whether its posts are shown to everyone; a guest
/// then gets only the name, the nickname and the avatar of the blog, and neither its lists (ADR-0099 §6) nor its tabs.
/// </summary>
public sealed class HiddenProfileApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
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
    public async Task TheOwnerHidesTheProfileAndKeepsItHidden()
    {
        var owner = Guid.CreateVersion7();

        var before = await SendAsync(HttpMethod.Get, "/api/v1/profiles/me/privacy", owner);
        var saved = await SendAsync(
            HttpMethod.Put, "/api/v1/profiles/me/privacy", owner, new { hiddenProfile = true, showPostsToEveryone = false });
        var after = await SendAsync(HttpMethod.Get, "/api/v1/profiles/me/privacy", owner);

        Assert.False(before.GetProperty("hiddenProfile").GetBoolean());
        Assert.True(before.GetProperty("showPostsToEveryone").GetBoolean());
        Assert.True(saved.GetProperty("hiddenProfile").GetBoolean());
        Assert.False(saved.GetProperty("showPostsToEveryone").GetBoolean());
        Assert.Equal(saved.GetRawText(), after.GetRawText());
    }

    [Fact]
    public async Task AGuestCannotChangeOrReadThePrivacy()
    {
        var read = await _client.GetAsync("/api/v1/profiles/me/privacy", Ct);
        var write = await _client.PutAsJsonAsync("/api/v1/profiles/me/privacy", new { hiddenProfile = true }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
    }

    [Fact]
    public async Task AGuestGetsOnlyTheNameNicknameAndAvatarOfAHiddenProfile()
    {
        var (blog, owner) = await HiddenBlogAsync();
        var reader = Guid.CreateVersion7();
        await api.SaveAsync<BlogsDbContext>(Subscriptions.Subscription.Create(reader, blog.Id, api.Time.GetUtcNow()));

        var guest = await GetOkAsync($"/api/v1/profiles/{blog.Id}");
        var byNickname = await GetOkAsync($"/api/v1/profiles/by-nickname/{blog.Nickname}");
        var signedIn = await SendAsync(HttpMethod.Get, $"/api/v1/profiles/{blog.Id}", reader);
        var own = await SendAsync(HttpMethod.Get, "/api/v1/profiles/me", owner);

        Assert.True(guest.GetProperty("hidden").GetBoolean());
        Assert.Equal("Скрытный", guest.GetProperty("name").GetString());
        Assert.Equal(blog.Nickname, guest.GetProperty("nickname").GetString());
        Assert.Equal(JsonValueKind.Null, guest.GetProperty("description").ValueKind);
        Assert.Equal(0, guest.GetProperty("subscriberCount").GetInt32());
        Assert.Equal(guest.GetRawText(), byNickname.GetRawText());
        Assert.True(signedIn.GetProperty("hidden").GetBoolean());
        Assert.Equal("О себе", signedIn.GetProperty("description").GetString());
        Assert.Equal(1, signedIn.GetProperty("subscriberCount").GetInt32());
        Assert.True(own.GetProperty("hidden").GetBoolean());
    }

    [Theory]
    [InlineData("/api/v1/blogs/{0}/subscribers", ProfileEndpoints.ProfileHiddenCode)]
    [InlineData("/api/v1/blogs/{0}/subscriptions", ProfileEndpoints.ProfileHiddenCode)]
    [InlineData("/api/v1/feeds/blogs/{0}", "posts.blog_hidden")]
    [InlineData("/api/v1/comments/blogs/{0}", "comments.blog_hidden")]
    public async Task TheListsAndTabsOfAHiddenProfileAreForSignedInReaders(string path, string code)
    {
        var (blog, _) = await HiddenBlogAsync();
        var address = string.Format(System.Globalization.CultureInfo.InvariantCulture, path, blog.Id);

        using var guest = await _client.GetAsync(address, Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.As(Guid.CreateVersion7().ToString("D"));
        using var signedIn = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, guest.StatusCode);
        Assert.Equal(code, await CodeAsync(guest));
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    [Fact]
    public async Task AnOpenProfileIsWholeForGuests()
    {
        var blog = await BlogAsync();

        var guest = await GetOkAsync($"/api/v1/profiles/{blog.Id}");

        Assert.False(guest.GetProperty("hidden").GetBoolean());
        Assert.Equal("О себе", guest.GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/blogs/{blog.Id}/subscribers", Ct)).StatusCode);
    }

    private async Task<Subsite> BlogAsync()
    {
        var blog = Subsite.CreatePersonal(Guid.CreateVersion7(), api.Time.GetUtcNow());
        blog.Rename("Скрытный");
        blog.Describe("О себе");
        blog.SetNickname($"hid{Guid.NewGuid():N}"[..20]);
        await api.SaveAsync<BlogsDbContext>(blog);
        return blog;
    }

    private async Task<(Subsite Blog, Guid Owner)> HiddenBlogAsync()
    {
        var blog = await BlogAsync();
        var owner = blog.OwnerAccountId!.Value;
        await SendAsync(HttpMethod.Put, "/api/v1/profiles/me/privacy", owner, new { hiddenProfile = true });
        return (blog, owner);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    private async Task<JsonElement> GetOkAsync(string path)
    {
        using var response = await _client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, Guid account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.As(account.ToString("D"));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
