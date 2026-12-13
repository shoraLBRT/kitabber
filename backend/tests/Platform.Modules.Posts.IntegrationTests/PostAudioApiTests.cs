using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Media;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E17-12 (ADR-0272): the reading of a long post aloud. An event asks for it once per text, the pass makes it with the
/// provider — here the fake, a failing, a hanging and a broken one — within the retries, the timeout and the budget, and
/// keeps the file in the media storage, where the player takes it; an edit, the author's switch and the post's deletion
/// remove the file. Only the author switches it, and the switch must be given.
/// </summary>
public sealed class PostAudioApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const int _minLength = 300;
    private readonly ConcurrentQueue<PostAudioRequested> _requested = new();
    private HttpClient _client = null!;
    private HostReceiveEndpointHandle? _endpoint;
    private Guid _author;
    private Guid _stranger;
    private Guid _blog;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "audio-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "audio-stranger@example.com");
        var blog = Subsite.CreatePersonal(_author, api.Time.GetUtcNow());
        _blog = blog.Id;
        await api.SaveAsync<BlogsDbContext>(blog, Subsite.CreatePersonal(_stranger, api.Time.GetUtcNow()));
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-audio-{Guid.NewGuid():N}",
            (_, e) => e.Handler<PostAudioRequested>(c =>
            {
                _requested.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await _endpoint.Ready;
    }

    public async ValueTask DisposeAsync()
    {
        if (_endpoint is not null)
        {
            await _endpoint.StopAsync(CancellationToken.None);
        }

        _client.Dispose();
    }

    [Fact]
    public async Task ALongPostIsReadAloudOncePerTextAndTheReaderGetsThePlayer()
    {
        var post = await SavePostAsync(Long("Огород"));

        await RequestAsync(post);
        await RequestAsync(post);
        var row = await RowAsync(post);
        Assert.Equal((PostAudioStatus.Pending, 1), (row!.Status, row.Version));
        Assert.Equal("pending", (await ReadAsync(post, _author)).GetProperty("state").GetString());
        Assert.Equal("none", (await ReadAsync(post, null)).GetProperty("state").GetString());

        Assert.Equal(1, await PassAsync(new FakeSpeechProvider()));

        var guest = await ReadAsync(post, null);
        var media = (await RowAsync(post))!.MediaId!.Value;
        Assert.Equal("ready", guest.GetProperty("state").GetString());
        Assert.Equal($"/api/v1/media/{media:D}/audio", guest.GetProperty("url").GetString());
        Assert.True(guest.GetProperty("automatic").GetBoolean());
        Assert.False(guest.GetProperty("manageable").GetBoolean());
        Assert.True((await ReadAsync(post, _author)).GetProperty("manageable").GetBoolean());
        Assert.Equal("fake", (await RowAsync(post))!.Provider);

        // The player takes the file from the public audio route of the Media module, in byte ranges, for a year.
        using var file = await _client.GetAsync(guest.GetProperty("url").GetString(), Ct);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("audio/wav", file.Content.Headers.ContentType?.MediaType);
        Assert.Contains("immutable", file.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(FakeSpeechProvider.Silence(8000), await file.Content.ReadAsByteArrayAsync(Ct));

        // The same text again: nothing to do; the cleanup of unused files keeps the file (ADR-0193).
        await RequestAsync(post);
        Assert.Equal(0, await PassAsync(new FakeSpeechProvider()));
        await using var scope = api.Services.CreateAsyncScope();
        var references = new PostMediaReferences(scope.ServiceProvider.GetRequiredService<PostsDbContext>());
        Assert.Contains(media, await references.FindReferencedAsync([media], Ct));
    }

    [Fact]
    public async Task AnEditRemovesTheOldFileAndAsksForANewOne()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);
        await PassAsync(new FakeSpeechProvider());
        var old = (await RowAsync(post))!.MediaId!.Value;

        await EditAsync(post, Long("Теплица"));
        await RequestAsync(post);

        Assert.Equal("none", (await ReadAsync(post, null)).GetProperty("state").GetString());
        Assert.False(await MediaExistsAsync(old));
        await PassAsync(new FakeSpeechProvider());
        var fresh = (await RowAsync(post))!.MediaId!.Value;
        Assert.NotEqual(old, fresh);
        Assert.True(await MediaExistsAsync(fresh));

        // Cut below the threshold: nothing to play, and the file goes.
        await EditAsync(post, "Коротко.");
        await RequestAsync(post);
        Assert.Equal((PostAudioStatus.None, null), ((await RowAsync(post))!.Status, (await RowAsync(post))!.MediaId));
        Assert.False(await MediaExistsAsync(fresh));
    }

    [Fact]
    public async Task ADeletedPostLosesItsFile()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);
        await PassAsync(new FakeSpeechProvider());
        var media = (await RowAsync(post))!.MediaId!.Value;

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var row = await db.Posts.SingleAsync(p => p.Id == post, Ct);
            row.Purge(api.Time.GetUtcNow());
            await db.SaveChangesAsync(Ct);
        }

        await RequestAsync(post);

        Assert.False(await MediaExistsAsync(media));
        Assert.Null((await RowAsync(post))!.MediaId);
    }

    [Fact]
    public async Task AShortPostATooLongOneOrADraftGetsNone()
    {
        var shortPost = await SavePostAsync("Поливаем вечером.");
        var longPost = await SavePostAsync(Long("Огород") + new string('а', 2000));
        var draft = await SavePostAsync(Long("Черновик"), publish: false);

        await RequestAsync(shortPost);
        await RequestAsync(longPost, maxLength: 1000);
        await RequestAsync(draft);

        Assert.Null(await RowAsync(shortPost));
        Assert.Null(await RowAsync(longPost));
        Assert.Null(await RowAsync(draft));
        Assert.Equal("none", (await ReadAsync(shortPost, null)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task TheAuthorTurnsTheReadingOffItIsHiddenAtOnceTheFileGoesAndOnAgain()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);
        await PassAsync(new FakeSpeechProvider());
        var media = (await RowAsync(post))!.MediaId!.Value;

        using var off = await SwitchAsync(post, _author, new { enabled = false });

        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal("off", (await off.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("state").GetString());
        var guest = await ReadAsync(post, null);
        Assert.Equal("none", guest.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, guest.GetProperty("url").ValueKind);
        Assert.Equal(post, (await RequestedAsync()).PostId);
        // The workers handle the switch: the file goes, and an edit is not sent to the provider.
        await RequestAsync(post);
        Assert.False(await MediaExistsAsync(media));
        await EditAsync(post, Long("Теплица"));
        await RequestAsync(post);
        Assert.Equal(0, await PassAsync(new FakeSpeechProvider()));

        using var on = await SwitchAsync(post, _author, new { enabled = true });

        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        await RequestAsync(post);
        Assert.Equal(1, await PassAsync(new FakeSpeechProvider()));
        Assert.Equal("ready", (await ReadAsync(post, null)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task OnlyTheAuthorSwitchesTheReading()
    {
        var post = await SavePostAsync(Long("Огород"));
        var draft = await SavePostAsync(Long("Черновик"), publish: false);

        using var stranger = await SwitchAsync(post, _stranger, new { enabled = false });
        using var anonymous = await SwitchAsync(post, null, new { enabled = false });
        using var missing = await SwitchAsync(Guid.NewGuid(), _author, new { enabled = false });
        using var othersDraft = await ReadResponseAsync(draft, _stranger);

        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, othersDraft.StatusCode);
        Assert.Null(await RowAsync(post));
    }

    [Fact]
    public async Task TheSwitchMustBeGiven()
    {
        var post = await SavePostAsync(Long("Огород"));

        using var empty = await SwitchAsync(post, _author, new { });

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("enabled", await empty.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailingProviderIsRetriedWithBackoffAndThenGivenUp()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);
        var failing = new FailingProvider();

        Assert.Equal(1, await PassAsync(failing));
        Assert.Equal(0, await PassAsync(failing));
        api.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await PassAsync(failing));
        api.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, await PassAsync(failing));

        Assert.Equal(PostAudioStatus.Failed, (await RowAsync(post))!.Status);
        Assert.Equal("failed", (await ReadAsync(post, _author)).GetProperty("state").GetString());
        Assert.Equal("none", (await ReadAsync(post, null)).GetProperty("state").GetString());
        api.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await PassAsync(failing));
        Assert.Equal(PostAudioRules.MaxAttempts, failing.Calls);
    }

    [Fact]
    public async Task AnAnswerThatIsNotAudioOrComesTooLateCountsAsAFailure()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);

        Assert.Equal(1, await PassAsync(new BrokenProvider()));
        api.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await PassAsync(new HangingProvider(), timeout: TimeSpan.FromMilliseconds(200)));

        var row = await RowAsync(post);
        Assert.Equal((PostAudioStatus.Pending, 2, null), (row!.Status, row.Attempts, row.MediaId));
    }

    [Fact]
    public async Task TheHourlyBudgetLimitsThePass()
    {
        var first = await SavePostAsync(Long("Огород"));
        var second = await SavePostAsync(Long("Теплица"));
        await RequestAsync(first);
        await RequestAsync(second);

        Assert.Equal(1, await PassAsync(new FakeSpeechProvider(), hourlyLimit: 1));
        Assert.Equal(0, await PassAsync(new FakeSpeechProvider(), hourlyLimit: 1));
        api.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(1, await PassAsync(new FakeSpeechProvider(), hourlyLimit: 1));
    }

    private PostAudios Audios(
        IServiceProvider services, ISpeechProvider provider, TimeSpan? timeout = null, int hourlyLimit = 100, int maxLength = 100_000) =>
        new(
            services.GetRequiredService<PostsDbContext>(),
            services.GetRequiredService<IHeldContent>(),
            provider,
            services.GetRequiredService<IGeneratedAudio>(),
            new PostAudioSettings(
                SpeechProviderKind.Fake, string.Empty, _minLength, maxLength, TimeSpan.FromSeconds(1), timeout ?? TimeSpan.FromSeconds(5), hourlyLimit),
            api.Time,
            NullLogger<PostAudios>.Instance);

    // What the consumer does with an event: the change saved after it returns, as with the inbox.
    private async Task RequestAsync(Guid post, int maxLength = 100_000)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await Audios(scope.ServiceProvider, new FakeSpeechProvider(), maxLength: maxLength).RequestAsync(post, Ct);
        await scope.ServiceProvider.GetRequiredService<PostsDbContext>().SaveChangesAsync(Ct);
    }

    private async Task<int> PassAsync(ISpeechProvider provider, TimeSpan? timeout = null, int hourlyLimit = 100)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await Audios(scope.ServiceProvider, provider, timeout, hourlyLimit).GenerateDueAsync(Ct);
    }

    private async Task<PostAudio?> RowAsync(Guid post)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().PostAudios.AsNoTracking()
            .SingleOrDefaultAsync(a => a.PostId == post, Ct);
    }

    private async Task<bool> MediaExistsAsync(Guid media)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AnyAsync(f => f.Id == media, Ct);
    }

    private async Task<Guid> SavePostAsync(string text, bool publish = true)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var post = Post.CreateDraft(_author, _blog, null, Body(text), api.Time.GetUtcNow());
        if (publish)
        {
            post.Publish(api.Time.GetUtcNow());
        }

        db.Posts.Add(post);
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private async Task EditAsync(Guid id, string text)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var post = await db.Posts.SingleAsync(p => p.Id == id, Ct);
        post.Edit(post.BlogId, post.Title, Body(text), api.Time.GetUtcNow());
        await db.SaveChangesAsync(Ct);
    }

    private async Task<PostAudioRequested> RequestedAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            if (_requested.TryPeek(out var requested))
            {
                return requested;
            }

            Assert.True(DateTime.UtcNow < deadline, "PostAudioRequested was not published in 30s");
            await Task.Delay(100, Ct);
        }
    }

    private static string Long(string start) =>
        $"{start}: первое предложение. Второе предложение о деле. "
        + string.Join(' ', Enumerable.Repeat("Ещё одно предложение, чтобы текст был длинным.", 10));

    private static string Body(string text) =>
        $$$"""{"version": 1, "blocks": [{"id": "p1", "type": "paragraph", "data": {"text": {{{JsonSerializer.Serialize(text)}}}}}]}""";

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

    private async Task<JsonElement> ReadAsync(Guid post, Guid? account)
    {
        using var response = await ReadResponseAsync(post, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<HttpResponseMessage> ReadResponseAsync(Guid post, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/posts/{post}/audio");
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<HttpResponseMessage> SwitchAsync(Guid post, Guid? account, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/posts/{post}/audio")
        {
            Content = JsonContent.Create(body),
        };
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private sealed class FailingProvider : ISpeechProvider
    {
        public int Calls { get; private set; }

        public string Name => "failing";

        public Task<SpeechAudio> SynthesizeAsync(string text, string voice, CancellationToken ct)
        {
            Calls++;
            throw new HttpRequestException("The provider is down");
        }
    }

    private sealed class HangingProvider : ISpeechProvider
    {
        public string Name => "hanging";

        public async Task<SpeechAudio> SynthesizeAsync(string text, string voice, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new SpeechAudio([]);
        }
    }

    // Answers with something that is not audio: the storage refuses it.
    private sealed class BrokenProvider : ISpeechProvider
    {
        public string Name => "broken";

        public Task<SpeechAudio> SynthesizeAsync(string text, string voice, CancellationToken ct) =>
            Task.FromResult(new SpeechAudio("<html>oops</html>"u8.ToArray()));
    }
}
