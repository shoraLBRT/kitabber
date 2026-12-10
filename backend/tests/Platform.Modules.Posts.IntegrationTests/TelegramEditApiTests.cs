using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-11 (FR-TG-4, ADR-0254): an edit of the channel's post offered to the author who edited the post on the platform.
/// The author reads it, applies it — a new version of the post — or dismisses it and keeps their text; either way the
/// offer ends and <see cref="TelegramPostEditSettled"/> takes its notification away. No one else sees or answers it.
/// </summary>
public sealed class TelegramEditApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _channel = "-1001000000098";
    private static readonly TelegramChat _chat = new(-1001000000098, TelegramChatKind.Channel, "Записки садовника", "sadovnik_edit");
    private readonly ConcurrentQueue<TelegramPostEditSettled> _settled = new();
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
        _author = await SaveConfirmedAccountAsync(1, "edit-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "edit-stranger@example.com");
        var now = api.Time.GetUtcNow();
        var blog = Subsite.CreatePersonal(_author, now);
        _blog = blog.Id;
        await api.SaveAsync<BlogsDbContext>(blog, Subsite.CreatePersonal(_stranger, now));
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-edit-settled-{Guid.NewGuid():N}",
            (_, e) => e.Handler<TelegramPostEditSettled>(c =>
            {
                _settled.Enqueue(c.Message);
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
    public async Task TheAuthorReadsAndAppliesTheOfferedEditAsANewVersion()
    {
        var post = await OfferAsync(80);

        using var offer = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/telegram-edit", _author);
        Assert.Equal(HttpStatusCode.OK, offer.StatusCode);
        var view = await offer.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Правка в канале 80", view.GetProperty("body").GetProperty("blocks")[0].GetProperty("data").GetProperty("text").GetString());

        using var applied = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/telegram-edit/apply", _author);

        Assert.Equal(HttpStatusCode.NoContent, applied.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var saved = await db.Posts.AsNoTracking().SingleAsync(p => p.Id == post, Ct);
        Assert.Contains("Правка в канале 80", saved.Body, StringComparison.Ordinal);
        var versions = await db.PostVersions.AsNoTracking().Where(v => v.PostId == post).OrderBy(v => v.Number)
            .Select(v => v.Kind).ToListAsync(Ct);
        Assert.Equal([PostVersionKind.Published, PostVersionKind.Edited], versions);
        var sync = await db.TelegramPostSyncs.AsNoTracking().SingleAsync(s => s.PostId == post, Ct);
        Assert.False(sync.HasOffer);
        // The post holds the channel's text again, so the next edit of the channel is applied without asking.
        Assert.Equal(TelegramPostSync.Fingerprint(saved.Title, saved.Body), sync.SyncedHash);
        Assert.Equal(_author, (await SettledAsync(post)).AuthorAccountId);
    }

    [Fact]
    public async Task ADismissedEditLeavesTheAuthorsText()
    {
        var post = await OfferAsync(81);

        using var dismissed = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/telegram-edit", _author);

        Assert.Equal(HttpStatusCode.NoContent, dismissed.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        Assert.Contains("Правка автора", (await db.Posts.AsNoTracking().SingleAsync(p => p.Id == post, Ct)).Body, StringComparison.Ordinal);
        Assert.False((await db.TelegramPostSyncs.AsNoTracking().SingleAsync(s => s.PostId == post, Ct)).HasOffer);
        await SettledAsync(post);
        using var again = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/telegram-edit/apply", _author);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task OnlyTheAuthorSeesAndAnswersTheOffer()
    {
        var post = await OfferAsync(82);

        using var stranger = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/telegram-edit", _stranger);
        using var strangerApply = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/telegram-edit/apply", _stranger);
        using var anonymous = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/telegram-edit", null);
        using var none = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{Guid.NewGuid()}/telegram-edit", _author);

        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, strangerApply.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramPostSyncs.AsNoTracking()
            .SingleAsync(s => s.PostId == post, Ct)).HasOffer);
    }

    // A published post of the channel that the author edited on the platform, with the channel's edit offered (ADR-0254).
    private async Task<Guid> OfferAsync(int message)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var now = api.Time.GetUtcNow();
        var key = message.ToString(CultureInfo.InvariantCulture);
        var post = Post.CreateImported(
            _author, _blog, null, Body($"Заметка {message}"), new PostSource(_channel, key, Url(message), now), now);
        post.Publish(now);
        var sync = TelegramPostSync.Track(post, _channel, [Message(message, $"Заметка {message}", now)], now);
        await PostVersions.RecordAsync(db, post, PostVersionKind.Published, now, ct: Ct);
        post.Edit(_blog, null, Body("Правка автора"), now);
        sync.Offer(null, Body($"Правка в канале {message}"), now);
        db.Posts.Add(post);
        db.TelegramPostSyncs.Add(sync);
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private static TelegramMessageReceived Message(int id, string text, DateTimeOffset at) => new()
    {
        UpdateId = 0,
        ReceivedAt = at,
        Chat = _chat,
        MessageId = id,
        SentAt = at,
        Text = text,
    };

    private async Task<TelegramPostEditSettled> SettledAsync(Guid post)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            if (_settled.FirstOrDefault(s => s.PostId == post) is { } settled)
            {
                return settled;
            }

            Assert.True(DateTime.UtcNow < deadline, "TelegramPostEditSettled was not published in 30s");
            await Task.Delay(100, Ct);
        }
    }

    private static Uri Url(int message) => new($"https://t.me/sadovnik_edit/{message}");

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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account)
    {
        using var request = new HttpRequestMessage(method, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
