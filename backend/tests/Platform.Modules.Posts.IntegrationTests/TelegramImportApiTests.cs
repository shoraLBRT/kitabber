using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;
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
        var import = TelegramImport.Start(_author, _blog, _channel, TelegramImportChoices.Default, now);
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
        var import = TelegramImport.Start(_author, _blog, _channel, TelegramImportChoices.Default, now);
        import.Hold("[]", 10, null, now);
        import.Advance(now);
        await api.SaveAsync<PostsDbContext>(import);
        api.Time.Advance(TimeSpan.FromMinutes(1));

        using var started = await SendAsync(HttpMethod.Post, _author);
        var next = await started.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.NotEqual(import.Id, next.GetProperty("id").GetGuid());
        Assert.Equal("running", next.GetProperty("status").GetString());
    }

    [Fact]
    public async Task TheChoicesAreRecordedOnTheImportAndAStoppedOneKeepsThem()
    {
        // #660 (ADR-0247): nothing chosen — the whole history with its files and without reposts.
        using var plain = await SendAsync(HttpMethod.Post, _author);
        var first = await plain.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("since").ValueKind);
        Assert.True(first.GetProperty("copyMedia").GetBoolean());
        Assert.False(first.GetProperty("includeReposts").GetBoolean());
        // E19-15 (ADR-0255): the comments of the discussion group come too unless the author leaves them.
        Assert.True(first.GetProperty("importComments").GetBoolean());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("commentsFailure").ValueKind);

        await ChangeAsync(first.GetProperty("id").GetGuid(), (i, now) =>
        {
            i.Hold("[]", 10, null, now);
            i.Advance(now);
        });
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var since = new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.FromHours(3));
        using var chosen = await SendAsync(
            HttpMethod.Post, _author, body: new { since, copyMedia = false, includeReposts = true, importComments = false });
        Assert.Equal(HttpStatusCode.Accepted, chosen.StatusCode);
        var import = await chosen.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(since, import.GetProperty("since").GetDateTimeOffset());
        Assert.False(import.GetProperty("copyMedia").GetBoolean());
        Assert.True(import.GetProperty("includeReposts").GetBoolean());
        Assert.False(import.GetProperty("importComments").GetBoolean());

        // The import stops; going on with other choices keeps the ones it was started with.
        await ChangeAsync(import.GetProperty("id").GetGuid(), (i, now) =>
        {
            i.CommentsNotRead(TelegramHistoryFailure.Unavailable, now);
            i.Stop(TelegramImportStopReason.Unavailable, now);
        });

        using var resumed = await SendAsync(
            HttpMethod.Post, _author, body: new { copyMedia = true, includeReposts = false, importComments = true });
        var after = await resumed.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(import.GetProperty("id").GetGuid(), after.GetProperty("id").GetGuid());
        Assert.Equal("running", after.GetProperty("status").GetString());
        Assert.Equal(since, after.GetProperty("since").GetDateTimeOffset());
        Assert.False(after.GetProperty("copyMedia").GetBoolean());
        Assert.True(after.GetProperty("includeReposts").GetBoolean());
        Assert.False(after.GetProperty("importComments").GetBoolean());
        // The gateway could not read the comments: the report says why.
        Assert.Equal("unavailable", after.GetProperty("commentsFailure").GetString());
    }

    private async Task ChangeAsync(Guid id, Action<TelegramImport, DateTimeOffset> change)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        change(await db.TelegramImports.SingleAsync(i => i.Id == id, Ct), api.Time.GetUtcNow());
        await db.SaveChangesAsync(Ct);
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

    [Fact]
    public async Task AnExportOfTheLinkedChannelStartsAnImportFromTheArchive()
    {
        var since = new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero);
        using var started = await UploadAsync(_author, Export(1000000088), since);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var import = await started.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("running", "archive"), (import.GetProperty("status").GetString(), import.GetProperty("source").GetString()));
        Assert.Equal(since, import.GetProperty("since").GetDateTimeOffset());
        Assert.False(import.GetProperty("copyMedia").GetBoolean());

        // One import of a channel runs at a time.
        using var again = await UploadAsync(_author, Export(1000000088));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(TelegramImportEndpoints.ImportRunning, await CodeOf(again));
    }

    [Fact]
    public async Task AnArchiveIsCheckedBeforeAnImportStarts()
    {
        using var anonymous = await UploadAsync(null, Export(1000000088));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var stranger = await UploadAsync(_stranger, Export(1000000088));
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(TelegramImportEndpoints.NotLinked, await CodeOf(stranger));

        using var other = await UploadAsync(_author, Export(1999999999));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, other.StatusCode);
        Assert.Equal(TelegramImportEndpoints.ArchiveWrongChannel, await CodeOf(other));

        using var notExport = await UploadAsync(_author, "PK not really"u8.ToArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notExport.StatusCode);
        Assert.Equal(TelegramImportEndpoints.ArchiveInvalid, await CodeOf(notExport));

        using var empty = await UploadAsync(_author, []);
        Assert.Equal(TelegramImportEndpoints.ArchiveInvalid, await CodeOf(empty));

        var group = TelegramExportArchive.Channel(1000000088);
        group["type"] = "private_group";
        using var notChannel = await UploadAsync(_author, TelegramExportArchive.Zip(group));
        Assert.Equal(TelegramImportEndpoints.ArchiveNotChannel, await CodeOf(notChannel));

        using var none = await SendAsync(HttpMethod.Get, _author);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    private static byte[] Export(long channel) => TelegramExportArchive.Zip(TelegramExportArchive.Channel(
        channel, TelegramExportArchive.Message(5, new DateTimeOffset(2025, 4, 1, 9, 0, 0, TimeSpan.Zero), "Первый пост")));

    private async Task<HttpResponseMessage> UploadAsync(Guid? account, byte[] archive, DateTimeOffset? since = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path + "/archive");
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(archive);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
        form.Add(file, "archive", "export.zip");
        if (since is { } from)
        {
            form.Add(new StringContent(from.ToString("O", System.Globalization.CultureInfo.InvariantCulture)), "since");
            form.Add(new StringContent("false"), "copyMedia");
        }

        request.Content = form;
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Guid? account, string? path = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path ?? Path);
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

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
