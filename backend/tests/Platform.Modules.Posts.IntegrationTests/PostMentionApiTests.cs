using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E05-21, ADR-0148: a mention in a post's text is stored as the blog's id alone, the post's view names the blog as it
/// is now, publishing announces <see cref="PostMentioned"/> with every blog mentioned and an edit of a published post
/// only the blogs it mentions anew; <c>/api/v1/tags/suggestions</c> gives the tags of published posts by a prefix.
/// </summary>
public sealed class PostMentionApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private readonly ConcurrentQueue<PostMentioned> _events = new();
    private HttpClient _client = null!;
    private HostReceiveEndpointHandle _endpoint = null!;
    private Guid _author;
    private Subsite _anna = null!;
    private Subsite _boris = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "author@example.com");
        var now = api.Time.GetUtcNow();
        _anna = Subsite.CreatePersonal(Guid.CreateVersion7(now), now);
        _anna.Rename("Анна");
        _anna.SetNickname($"anna{_author.ToString("N")[..8]}");
        _boris = Subsite.CreatePersonal(Guid.CreateVersion7(now.AddSeconds(1)), now);
        _boris.Rename("Борис");
        await api.SaveAsync<BlogsDbContext>(_anna, _boris);
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-post-mentioned-{Guid.NewGuid():N}",
            (_, e) => e.Handler<PostMentioned>(c =>
            {
                _events.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await _endpoint.Ready;
    }

    public async ValueTask DisposeAsync()
    {
        await _endpoint.StopAsync(CancellationToken.None);
        _client.Dispose();
    }

    [Fact]
    public async Task MentionKeepsTheIdAloneAndTheViewNamesTheBlogAsItIsNow()
    {
        var gone = Guid.CreateVersion7();
        var id = await CreateAsync(Paragraph(
            $"Привет, <a data-mention=\"{_anna.Id}\" href=\"https://evil.test/\">@Самозванец</a> и "
            + $"<a data-mention=\"{gone}\">@Ушедший</a>"));

        var post = await ReadAsync(id);
        var text = post.GetProperty("body").GetProperty("blocks")[0].GetProperty("data").GetProperty("text").GetString();
        Assert.Equal($"Привет, <a data-mention=\"{_anna.Id}\"></a> и <a data-mention=\"{gone}\"></a>", text);
        var mentions = post.GetProperty("mentions");
        var anna = mentions.GetProperty(_anna.Id.ToString());
        Assert.Equal(("Анна", _anna.Nickname), (anna.GetProperty("name").GetString(), anna.GetProperty("nickname").GetString()));
        Assert.False(mentions.TryGetProperty(gone.ToString(), out _));

        // A renamed blog is named anew: the post holds no name.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var blogs = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            (await blogs.Subsites.SingleAsync(b => b.Id == _anna.Id, Ct)).Rename("Анна Петрова");
            await blogs.SaveChangesAsync(Ct);
        }

        Assert.Equal("Анна Петрова",
            (await ReadAsync(id)).GetProperty("mentions").GetProperty(_anna.Id.ToString()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task PublishingTellsEveryMentionAndAnEditOnlyTheNewOnes()
    {
        var id = await CreateAsync(Paragraph($"<a data-mention=\"{_anna.Id}\"></a>"));
        // A draft tells no one.
        (await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", Input(Body(Paragraph(
            $"<a data-mention=\"{_anna.Id}\"></a> и <a data-mention=\"{_anna.Id}\"></a>"))), _author)).Dispose();
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", null, _author)).Dispose();
        var published = await NextAsync(id, 1);
        Assert.Equal([_anna.Id], published.MentionedBlogIds);
        Assert.Equal(_author, published.AuthorAccountId);

        (await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", Input(Body(Paragraph(
            $"<a data-mention=\"{_boris.Id}\"></a>, <a data-mention=\"{_anna.Id}\"></a>"))), _author)).Dispose();
        var edited = await NextAsync(id, 2);
        Assert.Equal([_boris.Id], edited.MentionedBlogIds);

        // An edit that mentions no one anew tells no one.
        (await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", Input(Body(Paragraph(
            $"Только <a data-mention=\"{_anna.Id}\"></a>"))), _author)).Dispose();
        await Task.Delay(500, Ct);
        Assert.Equal(2, _events.Count(e => e.PostId == id));
    }

    [Fact]
    public async Task MentionInACodeBlockIsNoMention()
    {
        var id = await CreateAsync(
            $$$"""{"id": "c1", "type": "code", "data": {"code": {{{JsonSerializer.Serialize($"<a data-mention=\"{_anna.Id}\"></a>")}}}, "language": "xml"}}""");

        Assert.Empty((await ReadAsync(id)).GetProperty("mentions").EnumerateObject());
    }

    [Fact]
    public async Task TagSuggestionsAreRecentlyPublishedTagsByPrefixTheMostUsedFirst()
    {
        await SavePostAsync("#кинозал давно", published: true);
        api.Time.Advance(TagSuggestionEndpoints.Window);
        await SavePostAsync("#кино и #кинотеатр", published: true);
        await SavePostAsync("Снова #кино", published: true);
        await SavePostAsync("#кинодраф в черновике", published: false);
        await SavePostAsync("#театр", published: true);

        Assert.Equal(["кино:2", "кинотеатр:1"], await SuggestAsync("%23КИН"));
    }

    [Fact]
    public async Task TagSuggestionsAreForSignedInAccountsOnly()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/tags/suggestions?q=кин", null, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task TagSuggestionsOfAPrefixComeFromTheCacheForAWhile()
    {
        await SavePostAsync("#весна", published: true);
        Assert.Equal(["весна:1"], await SuggestAsync("вес"));

        await SavePostAsync("#весна и #весло", published: true);

        Assert.Equal(["весна:1"], await SuggestAsync("ВЕС"));
        Assert.Equal(["весло:1"], await SuggestAsync("весл"));
    }

    [Fact]
    public async Task TagSuggestionsAreLimitedPerAccount()
    {
        for (var i = 0; i < TagSuggestionEndpoints.PolicyDefaults.PermitLimit; i++)
        {
            using var accepted = await SendAsync(HttpMethod.Get, "/api/v1/tags/suggestions?q=два%20слова", null, _author);
            Assert.Equal(HttpStatusCode.BadRequest, accepted.StatusCode);
        }

        using var limited = await SendAsync(HttpMethod.Get, "/api/v1/tags/suggestions?q=кин", null, _author);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("два%20слова")]
    public async Task PrefixThatCannotBeginATagIsAValidationError(string q)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/tags/suggestions?q={q}", null, _author);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<string[]> SuggestAsync(string q)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/tags/suggestions?q={q}", null, _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tags = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return [.. tags.EnumerateArray().Select(t => $"{t.GetProperty("name").GetString()}:{t.GetProperty("posts").GetInt32()}")];
    }

    private async Task<PostMentioned> NextAsync(Guid id, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (_events.Count(e => e.PostId == id) < count)
        {
            Assert.True(DateTime.UtcNow < deadline, $"PostMentioned #{count} was not published in 30s");
            await Task.Delay(100, Ct);
        }

        return _events.Where(e => e.PostId == id).ElementAt(count - 1);
    }

    private async Task SavePostAsync(string text, bool published)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var post = Post.CreateDraft(_author, _anna.Id, "Заголовок", PostFactory.Body(text), api.Time.GetUtcNow());
        if (published)
        {
            post.Publish(api.Time.GetUtcNow());
        }

        await api.SaveAsync<PostsDbContext>(post);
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

    private async Task<Guid> CreateAsync(string block)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input(Body(block)), _author);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> ReadAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static string Paragraph(string text) =>
        $$$"""{"id": "p1", "type": "paragraph", "data": {"text": {{{JsonSerializer.Serialize(text)}}}}}""";

    private static string Body(string block) => $$"""{"version": 1, "blocks": [{{block}}]}""";

    private static string Input(string body) => $$"""{"blogId": null, "title": "Пост", "body": {{body}}}""";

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
