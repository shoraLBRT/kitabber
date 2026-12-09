using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Telegram;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-07 (FR-TG-2, ADR-0241): <c>/api/v1/profiles/me/channels/{channel}/import</c> — one request starts the import of
/// a channel linked to the author's blog, the same address tells its progress and report (carried over, skipped, failed
/// with the reasons); a stopped import goes on from where it stopped, a running one is not started twice, and a channel
/// that is not the author's is not imported.
/// </summary>
public sealed class TelegramImportApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _channel = "-1001000000088";
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _stranger;
    private Guid _blog;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Path => $"/api/v1/profiles/me/channels/{_channel}/import";

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "import-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "import-stranger@example.com");
        var now = api.Time.GetUtcNow();
        var blog = Subsite.CreatePersonal(_author, now);
        _blog = blog.Id;
        await api.SaveAsync<BlogsDbContext>(
            blog, Subsite.CreatePersonal(_stranger, now), BlogChannel.Link(blog.Id, _channel, null, now));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task OneRequestStartsTheImportAndTheSecondChangesNothing()
    {
        using var started = await SendAsync(HttpMethod.Post, _author);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var import = await started.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("running", import.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, import.GetProperty("progress").ValueKind);
        Assert.Equal(0, import.GetProperty("imported").GetInt32());

        using var again = await SendAsync(HttpMethod.Post, _author);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.Equal(import.GetProperty("id").GetGuid(), (await again.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());

        using var read = await SendAsync(HttpMethod.Get, _author);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(import.GetProperty("id").GetGuid(), (await read.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task OnlyTheChannelOfTheAuthorsBlogIsImported()
    {
        using var anonymous = await SendAsync(HttpMethod.Post, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var stranger = await SendAsync(HttpMethod.Post, _stranger);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(TelegramImportEndpoints.NotLinked, await CodeOf(stranger));

        using var notChannel = await SendAsync(HttpMethod.Post, _author, "/api/v1/profiles/me/channels/sadovnik/import");
        Assert.Equal(HttpStatusCode.NotFound, notChannel.StatusCode);

        using var none = await SendAsync(HttpMethod.Get, _stranger);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    [Fact]
    public async Task TheReportCountsThePostsAndNamesTheSkippedAndFailedOnes()
    {
        var now = api.Time.GetUtcNow();
        var import = TelegramImport.Start(_author, _blog, _channel, now);
        import.Hold("[]", 200, 101, now);
        import.Advance(now);
        import.Stop(TelegramImportStopReason.Unavailable, now);
        var original = new Uri("https://t.me/c/1000000088/150");
        await api.SaveAsync<PostsDbContext>(
            import,
            TelegramImportItem.Of(import.Id, 200, TelegramImportOutcome.Imported, null, Guid.NewGuid(), null, now),
            TelegramImportItem.Of(import.Id, 190, TelegramImportOutcome.Imported, null, Guid.NewGuid(), null, now),
            TelegramImportItem.Of(import.Id, 160, TelegramImportOutcome.Skipped, TelegramImportReason.Repost, null, original, now),
            TelegramImportItem.Of(import.Id, 150, TelegramImportOutcome.Failed, TelegramImportReason.Invalid, null, original, now));

        using var read = await SendAsync(HttpMethod.Get, _author);
        var report = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("stopped", report.GetProperty("status").GetString());
        Assert.Equal("unavailable", report.GetProperty("stopReason").GetString());
        Assert.Equal(50, report.GetProperty("progress").GetInt32());
        Assert.Equal(
            (2, 1, 1),
            (report.GetProperty("imported").GetInt32(), report.GetProperty("skipped").GetInt32(), report.GetProperty("failed").GetInt32()));
        Assert.Equal(
            ["160 skipped repost", "150 failed invalid"],
            report.GetProperty("problems").EnumerateArray().Select(p =>
                $"{p.GetProperty("message").GetInt32()} {p.GetProperty("outcome").GetString()} {p.GetProperty("reason").GetString()}"));

        // Started again, the stopped import goes on from where it stopped.
        using var resumed = await SendAsync(HttpMethod.Post, _author);
        var again = await resumed.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((import.Id, "running"), (again.GetProperty("id").GetGuid(), again.GetProperty("status").GetString()));
        Assert.Equal(2, again.GetProperty("imported").GetInt32());
    }

    [Fact]
    public async Task AFinishedImportIsFollowedByANewOne()
    {
        var now = api.Time.GetUtcNow();
        var import = TelegramImport.Start(_author, _blog, _channel, now);
        import.Hold("[]", 10, null, now);
        import.Advance(now);
        await api.SaveAsync<PostsDbContext>(import);
        api.Time.Advance(TimeSpan.FromMinutes(1));

        using var started = await SendAsync(HttpMethod.Post, _author);
        var next = await started.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.NotEqual(import.Id, next.GetProperty("id").GetGuid());
        Assert.Equal("running", next.GetProperty("status").GetString());
    }

    private async Task<Guid> SaveConfirmedAccountAsync(int number, string email)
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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Guid? account, string? path = null)
    {
        using var request = new HttpRequestMessage(method, path ?? Path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
