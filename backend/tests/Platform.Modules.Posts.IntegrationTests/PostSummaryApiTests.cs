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
using Platform.Modules.Moderation.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E17-11 (ADR-0271): the automatic summary of a long post. An event asks for it once per text and the pass writes it
/// with the provider — here the fake, a failing and a hanging one — within the retries, the timeout and the budget; the
/// reader sees it with the mark of an automatic one, the author turns it off (hidden at once) and on again; only the
/// author switches it, and the switch must be given.
/// </summary>
public sealed class PostSummaryApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const int _minLength = 300;
    private readonly ConcurrentQueue<PostSummaryRequested> _requested = new();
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
        _author = await SaveConfirmedAccountAsync(1, "summary-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "summary-stranger@example.com");
        var blog = Subsite.CreatePersonal(_author, api.Time.GetUtcNow());
        _blog = blog.Id;
        await api.SaveAsync<BlogsDbContext>(blog, Subsite.CreatePersonal(_stranger, api.Time.GetUtcNow()));
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-summary-{Guid.NewGuid():N}",
            (_, e) => e.Handler<PostSummaryRequested>(c =>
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
    public async Task ALongPostGetsAnAutomaticSummaryOncePerTextAndTheReaderSeesIt()
    {
        var post = await SavePostAsync(Long("Огород"));

        await RequestAsync(post);
        await RequestAsync(post);
        var row = await RowAsync(post);
        Assert.Equal((PostSummaryStatus.Pending, 1), (row!.Status, row.Version));
        Assert.Equal("pending", (await ReadAsync(post, _author)).GetProperty("state").GetString());
        Assert.Equal("none", (await ReadAsync(post, null)).GetProperty("state").GetString());

        Assert.Equal(1, await PassAsync(new FakeSummaryProvider()));

        var guest = await ReadAsync(post, null);
        Assert.Equal("ready", guest.GetProperty("state").GetString());
        Assert.StartsWith("Огород", guest.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.True(guest.GetProperty("automatic").GetBoolean());
        Assert.False(guest.GetProperty("manageable").GetBoolean());
        Assert.True((await ReadAsync(post, _author)).GetProperty("manageable").GetBoolean());
        Assert.Equal("fake", (await RowAsync(post))!.Provider);

        // The same text again: nothing to do.
        await RequestAsync(post);
        Assert.Equal(0, await PassAsync(new FakeSummaryProvider()));
    }

    [Fact]
    public async Task AnEditDropsTheOldSummaryAndAsksForANewOne()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);
        await PassAsync(new FakeSummaryProvider());

        await EditAsync(post, Long("Теплица"));
        await RequestAsync(post);

        Assert.Equal("none", (await ReadAsync(post, null)).GetProperty("state").GetString());
        await PassAsync(new FakeSummaryProvider());
        Assert.StartsWith("Теплица", (await ReadAsync(post, null)).GetProperty("text").GetString(), StringComparison.Ordinal);

        // Cut below the threshold: nothing to show.
        await EditAsync(post, "Коротко.");
        await RequestAsync(post);
        Assert.Equal((PostSummaryStatus.None, null), ((await RowAsync(post))!.Status, (await RowAsync(post))!.Text));
    }

    [Fact]
    public async Task AShortPostOrADraftGetsNone()
    {
        var shortPost = await SavePostAsync("Поливаем вечером.");
        var draft = await SavePostAsync(Long("Черновик"), publish: false);

        await RequestAsync(shortPost);
        await RequestAsync(draft);

        Assert.Null(await RowAsync(shortPost));
        Assert.Null(await RowAsync(draft));
        Assert.Equal("none", (await ReadAsync(shortPost, null)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task TheAuthorTurnsTheSummaryOffItIsHiddenAtOnceAndOnAgain()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);
        await PassAsync(new FakeSummaryProvider());

        using var off = await SwitchAsync(post, _author, new { enabled = false });

        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal("off", (await off.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("state").GetString());
        var guest = await ReadAsync(post, null);
        Assert.Equal("none", guest.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, guest.GetProperty("text").ValueKind);
        // Off stops asking: an edit is not sent to the provider.
        await EditAsync(post, Long("Теплица"));
        await RequestAsync(post);
        Assert.Equal(0, await PassAsync(new FakeSummaryProvider()));

        using var on = await SwitchAsync(post, _author, new { enabled = true });

        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal(post, (await RequestedAsync()).PostId);
        await RequestAsync(post);
        await PassAsync(new FakeSummaryProvider());
        Assert.StartsWith("Теплица", (await ReadAsync(post, null)).GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyTheAuthorSwitchesTheSummary()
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

        Assert.Equal(PostSummaryStatus.Failed, (await RowAsync(post))!.Status);
        Assert.Equal("failed", (await ReadAsync(post, _author)).GetProperty("state").GetString());
        Assert.Equal("none", (await ReadAsync(post, null)).GetProperty("state").GetString());
        api.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await PassAsync(failing));
        Assert.Equal(PostSummaryRules.MaxAttempts, failing.Calls);
    }

    [Fact]
    public async Task AProviderThatDoesNotAnswerInTimeCountsAsAFailure()
    {
        var post = await SavePostAsync(Long("Огород"));
        await RequestAsync(post);

        Assert.Equal(1, await PassAsync(new HangingProvider(), timeout: TimeSpan.FromMilliseconds(200)));

        var row = await RowAsync(post);
        Assert.Equal((PostSummaryStatus.Pending, 1, null), (row!.Status, row.Attempts, row.Text));
    }

    [Fact]
    public async Task TheHourlyBudgetLimitsThePass()
    {
        var first = await SavePostAsync(Long("Огород"));
        var second = await SavePostAsync(Long("Теплица"));
        await RequestAsync(first);
        await RequestAsync(second);

        Assert.Equal(1, await PassAsync(new FakeSummaryProvider(), hourlyLimit: 1));
        Assert.Equal(0, await PassAsync(new FakeSummaryProvider(), hourlyLimit: 1));
        api.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(1, await PassAsync(new FakeSummaryProvider(), hourlyLimit: 1));
    }

    private PostSummaries Summaries(IServiceProvider services, ISummaryProvider provider, TimeSpan? timeout = null, int hourlyLimit = 100) =>
        new(
            services.GetRequiredService<PostsDbContext>(),
            services.GetRequiredService<IHeldContent>(),
            provider,
            new PostSummarySettings(SummaryProviderKind.Fake, _minLength, TimeSpan.FromSeconds(1), timeout ?? TimeSpan.FromSeconds(5), hourlyLimit),
            api.Time,
            NullLogger<PostSummaries>.Instance);

    // What the consumer does with an event: the change saved after it returns, as with the inbox.
    private async Task RequestAsync(Guid post)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await Summaries(scope.ServiceProvider, new FakeSummaryProvider()).RequestAsync(post, Ct);
        await scope.ServiceProvider.GetRequiredService<PostsDbContext>().SaveChangesAsync(Ct);
    }

    private async Task<int> PassAsync(ISummaryProvider provider, TimeSpan? timeout = null, int hourlyLimit = 100)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await Summaries(scope.ServiceProvider, provider, timeout, hourlyLimit).GenerateDueAsync(Ct);
    }

    private async Task<AutoSummary?> RowAsync(Guid post)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().PostSummaries.AsNoTracking()
            .SingleOrDefaultAsync(s => s.PostId == post, Ct);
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

    private async Task<PostSummaryRequested> RequestedAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            if (_requested.TryPeek(out var requested))
            {
                return requested;
            }

            Assert.True(DateTime.UtcNow < deadline, "PostSummaryRequested was not published in 30s");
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
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/posts/{post}/summary");
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<HttpResponseMessage> SwitchAsync(Guid post, Guid? account, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/posts/{post}/summary")
        {
            Content = JsonContent.Create(body),
        };
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private sealed class FailingProvider : ISummaryProvider
    {
        public int Calls { get; private set; }

        public string Name => "failing";

        public Task<string> SummarizeAsync(string text, CancellationToken ct)
        {
            Calls++;
            throw new HttpRequestException("The provider is down");
        }
    }

    private sealed class HangingProvider : ISummaryProvider
    {
        public string Name => "hanging";

        public async Task<string> SummarizeAsync(string text, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return string.Empty;
        }
    }
}
