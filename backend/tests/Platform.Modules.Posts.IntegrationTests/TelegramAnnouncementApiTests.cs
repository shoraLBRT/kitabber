using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Telegram;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-19 (FR-TG-8, ADR-0257): the author announces a post written on the platform with one action in every linked
/// channel whose announcements they turned on. A channel without the setting gets nothing; a post carried over from a
/// channel, a draft or someone else's post cannot be announced; a post is announced in a channel once.
/// </summary>
public sealed class TelegramAnnouncementApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _announcing = "-1001000000201";
    private const string _quiet = "-1001000000202";
    private readonly ConcurrentQueue<TelegramAnnouncementRequested> _requested = new();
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
        _author = await SaveConfirmedAccountAsync(1, "announce-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "announce-stranger@example.com");
        var now = api.Time.GetUtcNow();
        var blog = Subsite.CreatePersonal(_author, now);
        _blog = blog.Id;
        var announcing = BlogChannel.Link(blog.Id, _announcing, new Uri("https://t.me/sadovnik_announce"), now);
        announcing.ChangeAnnouncements(true);
        await api.SaveAsync<BlogsDbContext>(
            blog, Subsite.CreatePersonal(_stranger, now), announcing, BlogChannel.Link(blog.Id, _quiet, null, now.AddSeconds(1)));
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-announcement-{Guid.NewGuid():N}",
            (_, e) => e.Handler<TelegramAnnouncementRequested>(c =>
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
    public async Task OneActionAnnouncesThePostInTheChannelsWithAnnouncementsOnOnly()
    {
        var post = await SavePostAsync(native: true);

        using var before = await SendAsync(HttpMethod.Get, post, _author);
        var ready = await before.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(ready.GetProperty("announceable").GetBoolean());
        Assert.Equal(
            [(_announcing, "ready")],
            ready.GetProperty("channels").EnumerateArray()
                .Select(c => (c.GetProperty("channel").GetString(), c.GetProperty("status").GetString())));

        using var announced = await SendAsync(HttpMethod.Post, post, _author);

        Assert.Equal(HttpStatusCode.Accepted, announced.StatusCode);
        var view = await announced.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("sending", view.GetProperty("channels")[0].GetProperty("status").GetString());
        await using var scope = api.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramAnnouncements.AsNoTracking()
            .SingleAsync(Ct);
        Assert.Equal((post, _announcing, TelegramAnnouncementStatus.Sending), (row.PostId, row.Channel, row.Status));
        Assert.Equal(row.Id, (await RequestedAsync()).AnnouncementId);

        // Announced once: a second action has nothing to send.
        using var again = await SendAsync(HttpMethod.Post, post, _author);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains(TelegramAnnouncementEndpoints.NothingToAnnounceCode, await again.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APostFromTelegramOrADraftIsNotAnnounced()
    {
        var imported = await SavePostAsync(native: false);
        var draft = await SavePostAsync(native: true, publish: false);

        using var fromChannel = await SendAsync(HttpMethod.Post, imported, _author);
        using var unpublished = await SendAsync(HttpMethod.Post, draft, _author);
        using var view = await SendAsync(HttpMethod.Get, imported, _author);

        Assert.Equal(HttpStatusCode.Conflict, fromChannel.StatusCode);
        Assert.Contains(TelegramAnnouncementEndpoints.NotAnnounceableCode, await fromChannel.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, unpublished.StatusCode);
        Assert.False((await view.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("announceable").GetBoolean());
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramAnnouncements.AnyAsync(Ct));
    }

    [Fact]
    public async Task WithoutAChannelWithAnnouncementsOnThereIsNothingToAnnounce()
    {
        var post = await SavePostAsync(native: true);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            (await blogs.Channels.SingleAsync(c => c.Channel == _announcing, Ct)).ChangeAnnouncements(false);
            await blogs.SaveChangesAsync(Ct);
        }

        using var announced = await SendAsync(HttpMethod.Post, post, _author);

        Assert.Equal(HttpStatusCode.Conflict, announced.StatusCode);
        Assert.Contains(TelegramAnnouncementEndpoints.NothingToAnnounceCode, await announced.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyTheAuthorAnnouncesTheirPost()
    {
        var post = await SavePostAsync(native: true);

        using var stranger = await SendAsync(HttpMethod.Post, post, _stranger);
        using var anonymous = await SendAsync(HttpMethod.Get, post, null);
        using var none = await SendAsync(HttpMethod.Post, Guid.NewGuid(), _author);

        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    private async Task<Guid> SavePostAsync(bool native, bool publish = true)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var now = api.Time.GetUtcNow();
        var post = native
            ? Post.CreateDraft(_author, _blog, "Полив в жару", Body("Поливаем вечером, под корень."), now)
            : Post.CreateImported(
                _author, _blog, null, Body("Из канала"),
                new PostSource(_announcing, "7", new Uri("https://t.me/sadovnik_announce/7"), now), now);
        if (publish)
        {
            post.Publish(now);
        }

        db.Posts.Add(post);
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private async Task<TelegramAnnouncementRequested> RequestedAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            if (_requested.TryPeek(out var requested))
            {
                return requested;
            }

            Assert.True(DateTime.UtcNow < deadline, "TelegramAnnouncementRequested was not published in 30s");
            await Task.Delay(100, Ct);
        }
    }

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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Guid post, Guid? account)
    {
        using var request = new HttpRequestMessage(method, $"/api/v1/posts/{post}/telegram-announcement");
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
