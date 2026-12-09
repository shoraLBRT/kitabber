using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Channels;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-10 (FR-TG-4, ADR-0243): the answer to a proposal of a channel's post. «Опубликовать» is one request — the
/// publication of the draft; «Пропустить» deletes the draft; either way the relay's row records the answer and
/// <see cref="TelegramPostProposalSettled"/> takes the notification away. Publishing the draft from the editor answers the
/// proposal too; another author's proposal is not answered by anyone else.
/// </summary>
public sealed class TelegramProposalApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _channel = "-1001000000099";
    private static readonly TelegramChat _chat = new(-1001000000099, TelegramChatKind.Channel, "Записки садовника", "sadovnik_offer");
    private readonly ConcurrentQueue<TelegramPostProposalSettled> _settled = new();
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
        _author = await SaveConfirmedAccountAsync(1, "offer-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "offer-stranger@example.com");
        var now = api.Time.GetUtcNow();
        var blog = Subsite.CreatePersonal(_author, now);
        _blog = blog.Id;
        await api.SaveAsync<BlogsDbContext>(
            blog, Subsite.CreatePersonal(_stranger, now), BlogChannel.Link(blog.Id, _channel, null, now));
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-proposal-settled-{Guid.NewGuid():N}",
            (_, e) => e.Handler<TelegramPostProposalSettled>(c =>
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
    public async Task OneRequestPublishesTheProposal()
    {
        var post = await ProposeAsync(70);

        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/publish", _author);

        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        Assert.Equal("published", (await published.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString());
        var relay = await RelayAsync(70);
        Assert.Equal((TelegramRelayStatus.Published, post), (relay.Status, relay.PostId));
        var settled = await SettledAsync(post);
        Assert.Equal((_author, true), (settled.AuthorAccountId, settled.Published));
    }

    [Fact]
    public async Task ASkippedProposalIsDeletedAndRemembered()
    {
        var post = await ProposeAsync(71);

        using var skipped = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}", _author);

        Assert.Equal(HttpStatusCode.NoContent, skipped.StatusCode);
        var relay = await RelayAsync(71);
        Assert.Equal((TelegramRelayStatus.Skipped, TelegramRelayReason.Declined, post), (relay.Status, relay.Reason, relay.PostId));
        var settled = await SettledAsync(post);
        Assert.Equal((_author, false), (settled.AuthorAccountId, settled.Published));
        // The draft is gone from «Черновики», but its source stays: the relay sees the message is there already.
        await using var scope = api.Services.CreateAsyncScope();
        var draft = await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == post, Ct);
        Assert.NotNull(draft.DeletedAt);
        Assert.Equal((_channel, "71"), (draft.SourceChannel, draft.SourceMessage));
    }

    [Fact]
    public async Task OnlyTheAuthorAnswersAndAnAnswerIsGivenOnce()
    {
        var post = await ProposeAsync(72);

        using var stranger = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/publish", _stranger);
        using var anonymous = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}", null);

        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(TelegramRelayStatus.Proposed, (await RelayAsync(72)).Status);

        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/publish", _author)).Dispose();
        // Deleting the published post later is not a skip: the proposal was answered already.
        (await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}", _author)).Dispose();
        Assert.Equal(TelegramRelayStatus.Published, (await RelayAsync(72)).Status);
        await SettledAsync(post);
        await Task.Delay(500, Ct);
        Assert.Single(_settled, s => s.PostId == post);
    }

    [Fact]
    public async Task AnOrdinaryDraftAnswersNothing()
    {
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var now = api.Time.GetUtcNow();
            var draft = Post.CreateImported(
                _author, _blog, null, Body("Без предложения"), new PostSource(_channel, "73", Url(73), now), now);
            db.Posts.Add(draft);
            await db.SaveChangesAsync(Ct);
            using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{draft.Id}/publish", _author);
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        }

        await Task.Delay(500, Ct);
        Assert.Empty(_settled);
    }

    // A proposal as the relay makes it (ADR-0242): the author's draft of the channel's post and its row.
    private async Task<Guid> ProposeAsync(int message)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        var now = api.Time.GetUtcNow();
        var post = Post.CreateImported(
            _author, _blog, null, Body($"Заметка {message}"),
            new PostSource(_channel, message.ToString(System.Globalization.CultureInfo.InvariantCulture), Url(message), now), now);
        var relay = TelegramRelay.Receive(
            _channel,
            new ChannelRelay(_blog, _author, ChannelRelayMode.Confirm),
            new TelegramMessageReceived
            {
                UpdateId = 0,
                ReceivedAt = now,
                Chat = _chat,
                MessageId = message,
                SentAt = now,
                Text = $"Заметка {message}",
            },
            now);
        relay.Proposed(post.Id, null, now);
        db.Posts.Add(post);
        db.TelegramRelays.Add(relay);
        await db.SaveChangesAsync(Ct);
        return post.Id;
    }

    private async Task<TelegramRelay> RelayAsync(int message)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().TelegramRelays.AsNoTracking()
            .SingleAsync(r => r.Channel == _channel && r.Message == message, Ct);
    }

    private async Task<TelegramPostProposalSettled> SettledAsync(Guid post)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            if (_settled.FirstOrDefault(s => s.PostId == post) is { } settled)
            {
                return settled;
            }

            Assert.True(DateTime.UtcNow < deadline, "TelegramPostProposalSettled was not published in 30s");
            await Task.Delay(100, Ct);
        }
    }

    private static Uri Url(int message) => new($"https://t.me/sadovnik_offer/{message}");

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
