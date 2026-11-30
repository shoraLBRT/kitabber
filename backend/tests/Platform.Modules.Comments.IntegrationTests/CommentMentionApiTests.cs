using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E09-11 (ADR-0165): mentions in comments. A mention keeps the blog's id alone and is read with the blog's current
/// name; a new comment carries the people it mentions, an edit only the ones it adds; the suggestion's participants are
/// the post's author and the latest commenters, without the reader and the people the reader blocked.
/// </summary>
public sealed class CommentMentionApiTests(CommentsApi api) : IClassFixture<CommentsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _anna;
    private Guid _boris;
    private Subsite _annaBlog = null!;
    private Subsite _borisBlog = null!;
    private Subsite _authorBlog = null!;
    private Subsite _topic = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var tag = Guid.CreateVersion7().ToString("N")[..8];
        _author = await SaveConfirmedAccountAsync(1, $"author{tag}@example.com");
        _anna = await SaveConfirmedAccountAsync(2, $"anna{tag}@example.com");
        _boris = await SaveConfirmedAccountAsync(3, $"boris{tag}@example.com");
        var now = api.Time.GetUtcNow();
        _authorBlog = Subsite.CreatePersonal(_author, now);
        _authorBlog.Rename("Автор Поста");
        _annaBlog = Subsite.CreatePersonal(_anna, now);
        _annaBlog.Rename("Анна");
        _annaBlog.SetNickname($"anna{tag}");
        _borisBlog = Subsite.CreatePersonal(_boris, now);
        _borisBlog.Rename("Борис");
        _topic = Subsite.CreateTopic("Игры", $"games{tag}", _boris, now);
        await api.SaveAsync<BlogsDbContext>(_authorBlog, _annaBlog, _borisBlog, _topic);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task MentionKeepsTheIdAloneAndIsReadWithTheCurrentName()
    {
        var post = await SavePostAsync();
        using var created = await CommentAsync(
            post.Id, $"Привет, <a data-mention=\"{_annaBlog.Id.ToString("D").ToUpperInvariant()}\">@Подделка</a>!", _boris);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var view = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal($"Привет, {CommentMentions.Markup(_annaBlog.Id)}!", view.GetProperty("text").GetString());
        Assert.Equal("Анна", view.GetProperty("mentions").GetProperty(_annaBlog.Id.ToString("D")).GetProperty("name").GetString());

        await RenameAsync(_annaBlog.Id, "Анна Петрова");
        using var tree = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post.Id}/comments", null, null);
        var comment = (await tree.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("comments")[0];
        var mention = comment.GetProperty("mentions").GetProperty(_annaBlog.Id.ToString("D"));
        Assert.Equal(("Анна Петрова", _annaBlog.Nickname), (mention.GetProperty("name").GetString(),
            mention.GetProperty("nickname").GetString()));
    }

    [Fact]
    public async Task NewCommentCarriesTheOwnersOfThePersonalBlogsItMentionsButNotTheAuthorNorATopic()
    {
        var events = new ConcurrentQueue<CommentPosted>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"comments-tests-mention-posted-{Guid.NewGuid():N}",
            (_, e) => e.Handler<CommentPosted>(c =>
            {
                events.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            var post = await SavePostAsync();
            var text = string.Concat(
                CommentMentions.Markup(_annaBlog.Id), " ", CommentMentions.Markup(_borisBlog.Id), " ",
                CommentMentions.Markup(_topic.Id), " ", CommentMentions.Markup(_annaBlog.Id));
            using var created = await CommentAsync(post.Id, text, _boris);
            var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

            var posted = await WaitForAsync(events, e => e.CommentId == id);
            Assert.Equal([_anna], posted.MentionedAccountIds);
        }
        finally
        {
            await endpoint.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EditTellsOnlyThePeopleItMentionsAnew()
    {
        var events = new ConcurrentQueue<CommentMentionsAdded>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"comments-tests-mentions-added-{Guid.NewGuid():N}",
            (_, e) => e.Handler<CommentMentionsAdded>(c =>
            {
                events.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            var post = await SavePostAsync();
            using var created = await CommentAsync(post.Id, CommentMentions.Markup(_annaBlog.Id), _author);
            var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

            using var same = await EditAsync(id, $"{CommentMentions.Markup(_annaBlog.Id)} и всё", _author);
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
            using var added = await EditAsync(
                id, $"{CommentMentions.Markup(_annaBlog.Id)} и {CommentMentions.Markup(_borisBlog.Id)}", _author);
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);

            var mentioned = await WaitForAsync(events, e => e.CommentId == id);
            Assert.Equal((post.Id, _author, [_boris]), (mentioned.PostId, mentioned.AuthorAccountId,
                mentioned.MentionedAccountIds.ToArray()));
            await Task.Delay(500, Ct);
            Assert.Single(events, e => e.CommentId == id);
        }
        finally
        {
            await endpoint.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ParticipantsAreThePostsAuthorThenTheLatestCommentersWithoutTheReaderAndTheBlocked()
    {
        var post = await SavePostAsync();
        var carol = await SaveConfirmedAccountAsync(4, $"carol{Guid.NewGuid():N}"[..20] + "@example.com");
        await CreateAsync(post.Id, "Первый", _anna);
        await CreateAsync(post.Id, "Второй", _boris);
        await CreateAsync(post.Id, "Мой", carol);

        using var all = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post.Id}/participants", null, carol);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Equal([_authorBlog.Id, _borisBlog.Id, _annaBlog.Id], await BlogIdsOf(all));

        using var blocked = await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{_boris}", null, carol);
        Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);
        using var withoutBlocked = await SendAsync(
            HttpMethod.Get, $"/api/v1/posts/{post.Id}/participants?q=@", null, carol);
        Assert.Equal([_authorBlog.Id, _annaBlog.Id], await BlogIdsOf(withoutBlocked));

        using var byWord = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post.Id}/participants?q=пос", null, carol);
        Assert.Equal([_authorBlog.Id], await BlogIdsOf(byWord));
        using var byNickname = await SendAsync(
            HttpMethod.Get, $"/api/v1/posts/{post.Id}/participants?q=ANNA&limit=1", null, carol);
        Assert.Equal([_annaBlog.Id], await BlogIdsOf(byNickname));
    }

    [Fact]
    public async Task ParticipantsAreForSignedInAccountsUnderAPublishedPostWithinTheLimits()
    {
        var post = await SavePostAsync();
        using var guest = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post.Id}/participants", null, null);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        using var missing = await SendAsync(
            HttpMethod.Get, $"/api/v1/posts/{Guid.CreateVersion7()}/participants", null, _anna);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var wide = await SendAsync(
            HttpMethod.Get, $"/api/v1/posts/{post.Id}/participants?limit=21", null, _anna);
        Assert.Equal(HttpStatusCode.BadRequest, wide.StatusCode);
    }

    private static async Task<T> WaitForAsync<T>(ConcurrentQueue<T> events, Func<T, bool> match)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!events.Any(match))
        {
            Assert.True(DateTime.UtcNow < deadline, "the event was not published in 30s");
            await Task.Delay(100, Ct);
        }

        return events.First(match);
    }

    private static async Task<Guid[]> BlogIdsOf(HttpResponseMessage response) =>
        [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()
            .Select(p => p.GetProperty("blogId").GetGuid())];

    private async Task RenameAsync(Guid blogId, string name)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        (await blogs.Subsites.SingleAsync(b => b.Id == blogId, Ct)).Rename(name);
        await blogs.SaveChangesAsync(Ct);
    }

    private async Task CreateAsync(Guid postId, string text, Guid account)
    {
        using var response = await CommentAsync(postId, text, account);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        api.Time.Advance(TimeSpan.FromSeconds(1));
    }

    private Task<HttpResponseMessage> CommentAsync(Guid postId, string text, Guid account) =>
        SendAsync(HttpMethod.Post, $"/api/v1/posts/{postId}/comments", JsonSerializer.Serialize(new { text }), account);

    private Task<HttpResponseMessage> EditAsync(Guid id, string text, Guid account) =>
        SendAsync(HttpMethod.Patch, $"/api/v1/comments/{id}", JsonSerializer.Serialize(new { text }), account);

    private async Task<Post> SavePostAsync()
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(Guid.CreateVersion7(now), _author, "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return post;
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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? content, Guid? account)
    {
        using var request = new HttpRequestMessage(method, path);
        if (content is not null)
        {
            request.Content = new StringContent(content, Encoding.UTF8, "application/json");
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
