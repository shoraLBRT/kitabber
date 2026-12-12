using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Blogs.Profiles;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E16-09 (ADR-0259) on a real database: an administrator puts and takes the free mark of authenticity of a personal
/// blog, the blog's page and the cards show it beside the name; a moderator, the owner and a guest may not.
/// </summary>
public sealed class AdminBlogVerificationApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _admin;
    private Guid _moderator;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _admin = await SaveAccountAsync(1, "verify-admin@example.com");
        _moderator = await SaveAccountAsync(2, "verify-moderator@example.com");
        await GrantAsync(_admin, Roles.Admin);
        await GrantAsync(_moderator, Roles.Moderator);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task OnlyAnAdminMarksABlog()
    {
        var (blog, owner) = await PersonAsync("press");

        foreach (var account in new Guid?[] { _moderator, owner, null })
        {
            var put = await SendAsync(HttpMethod.Put, Path(blog.Id), account, new { verified = true });
            Assert.Equal(account is null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, put.Status);
        }

        Assert.False(await VerifiedAsync(blog.Id));
    }

    [Fact]
    public async Task TheMarkShowsBesideTheNameUntilItIsTaken()
    {
        var (blog, owner) = await PersonAsync("publisher");

        var put = await SendAsync(HttpMethod.Put, Path(blog.Id), _admin, new { verified = true, note = "  Сайт издательства  " });

        Assert.Equal(HttpStatusCode.OK, put.Status);
        Assert.True(put.Body.GetProperty("verified").GetBoolean());
        Assert.Equal(api.Time.GetUtcNow(), put.Body.GetProperty("verifiedAt").GetDateTimeOffset());
        Assert.True(await VerifiedAsync(blog.Id));
        var page = await SendAsync(HttpMethod.Get, $"/api/v1/profiles/by-nickname/{blog.Nickname}", null);
        Assert.True(page.Body.GetProperty("verified").GetBoolean());
        Assert.True(Assert.Single(await CardsAsync(owner)).Verified);

        var again = await SendAsync(HttpMethod.Put, Path(blog.Id), _admin, new { verified = true });
        var taken = await SendAsync(HttpMethod.Put, Path(blog.Id), _admin, new { verified = false });

        Assert.Equal(put.Body.GetProperty("verifiedAt").GetDateTimeOffset(), again.Body.GetProperty("verifiedAt").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.OK, taken.Status);
        Assert.False(taken.Body.GetProperty("verified").GetBoolean());
        Assert.Equal(JsonValueKind.Null, taken.Body.GetProperty("verifiedAt").ValueKind);
        Assert.False((await SendAsync(HttpMethod.Get, $"/api/v1/profiles/{blog.Id}", null)).Body.GetProperty("verified").GetBoolean());
        Assert.False(Assert.Single(await CardsAsync(owner)).Verified);
    }

    [Fact]
    public async Task OnlyAPersonalBlogIsMarkedAndTheNoteHasALimit()
    {
        var (blog, owner) = await PersonAsync("author");
        var topic = Subsite.CreateTopic("Книги", "books_verified", owner, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(topic);

        var ofTopic = await SendAsync(HttpMethod.Put, Path(topic.Id), _admin, new { verified = true });
        var missing = await SendAsync(HttpMethod.Put, Path(Guid.CreateVersion7()), _admin, new { verified = true });
        var tooLong = await SendAsync(
            HttpMethod.Put, Path(blog.Id), _admin,
            new { verified = true, note = new string('а', AdminBlogVerificationEndpoints.NoteMaxLength + 1) });

        Assert.Equal(HttpStatusCode.Conflict, ofTopic.Status);
        Assert.Equal(AdminBlogVerificationEndpoints.NotPersonalCode, ofTopic.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.Status);
        Assert.Equal(["note"], [.. tooLong.Body.GetProperty("errors").EnumerateObject().Select(p => p.Name)]);
        Assert.False(await VerifiedAsync(blog.Id));
    }

    private static string Path(Guid blogId) => $"/api/v1/admin/blogs/{blogId}/verification";

    private async Task<bool> VerifiedAsync(Guid blogId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        return (await db.Subsites.AsNoTracking().SingleAsync(s => s.Id == blogId, Ct)).VerifiedAt is not null;
    }

    private async Task<IReadOnlyList<BlogCard>> CardsAsync(Guid owner)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IBlogDirectory>().CardsAsync([], [owner], Ct);
    }

    private async Task<(Subsite Blog, Guid Account)> PersonAsync(string nickname)
    {
        var account = Guid.CreateVersion7();
        var blog = Subsite.CreatePersonal(account, api.Time.GetUtcNow());
        blog.SetNickname(nickname);
        await api.SaveAsync<BlogsDbContext>(blog);
        return (blog, account);
    }

    private async Task<Guid> SaveAccountAsync(int number, string email)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(number)),
            CreatedAt = api.Time.GetUtcNow(),
        };
        account.ConfirmEmail(email, email, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task GrantAsync(Guid account, string role)
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO identity.account_roles (account_id, role, granted_at) VALUES (@a, @r, now())", connection);
        insert.Parameters.AddWithValue("a", account);
        insert.Parameters.AddWithValue("r", role);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, Guid? account, object? body = null)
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

        using var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}
