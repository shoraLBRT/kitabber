using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Comments;
using Platform.Modules.Identity;
using Platform.Modules.Posts;
using Platform.Modules.Reactions.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Reactions.IntegrationTests;

/// <summary>
/// E10-06 (ADR-0185): the karma pass sums the ratings of an author's posts and comments, and the karma thresholds of
/// the settings refuse reactions and new topics to an account below them.
/// </summary>
public sealed class KarmaApiTests(ReactionsApi api) : IClassFixture<ReactionsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _reader;
    private Guid _other;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveAccountAsync(1, "author@example.com");
        _reader = await SaveAccountAsync(2, "reader@example.com");
        _other = await SaveAccountAsync(3, "other@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PassSumsTheRatingsOfTheAuthorsPostsAndComments()
    {
        var post = await SavePostAsync(_author);
        var comment = await SaveCommentAsync(post.Id, _author);
        var readersComment = await SaveCommentAsync(post.Id, _reader);
        await ReactAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _reader);
        await ReactAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _other);
        await ReactAsync(HttpMethod.Put, $"/api/v1/comments/{comment.Id}/reaction", _other);
        await ReactAsync(HttpMethod.Put, $"/api/v1/comments/{readersComment.Id}/reaction", _author);

        Assert.Equal(0, await KarmaOfAsync(_author));
        Assert.Equal(new KarmaPass(0, 0, 2, 0), await RunAsync());
        Assert.Equal(3, await KarmaOfAsync(_author));
        Assert.Equal(1, await KarmaOfAsync(_reader));
        Assert.Equal(0, await KarmaOfAsync(_other));

        // Nothing changed: nothing is written.
        Assert.Equal(new KarmaPass(0, 0, 0, 0), await RunAsync());

        await ReactAsync(HttpMethod.Delete, $"/api/v1/posts/{post.Id}/reaction", _other);
        await ReactAsync(HttpMethod.Delete, $"/api/v1/comments/{readersComment.Id}/reaction", _author);
        Assert.Equal(new KarmaPass(0, 0, 1, 1), await RunAsync());
        Assert.Equal(2, await KarmaOfAsync(_author));
        Assert.Equal(0, await KarmaOfAsync(_reader));
    }

    [Fact]
    public async Task PassFindsTheAuthorsOfRatingsKeptBeforeKarma()
    {
        var post = await SavePostAsync(_author);
        var comment = await SaveCommentAsync(post.Id, _reader);
        var gone = Guid.CreateVersion7();
        await api.SaveAsync<ReactionsDbContext>(
            new Rating { TargetKind = ReactionTarget.Post, TargetId = post.Id, PostId = post.Id, Value = 4 },
            new Rating { TargetKind = ReactionTarget.Comment, TargetId = comment.Id, PostId = post.Id, Value = 2 },
            new Rating { TargetKind = ReactionTarget.Post, TargetId = gone, PostId = gone, Value = 7 });

        Assert.Equal(new KarmaPass(2, 1, 2, 0), await RunAsync());
        Assert.Equal(4, await KarmaOfAsync(_author));
        Assert.Equal(2, await KarmaOfAsync(_reader));
        Assert.Equal(new KarmaPass(0, 0, 0, 0), await RunAsync());

        // A new reaction on an old rating keeps its author.
        await ReactAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _reader);
        await RunAsync();
        Assert.Equal(1, await KarmaOfAsync(_author));
    }

    [Fact]
    public async Task NegativeKarmaPutsNoReactionButTakesOneBack()
    {
        var post = await SavePostAsync(_author);
        var comment = await SaveCommentAsync(post.Id, _author);
        Assert.Equal(HttpStatusCode.OK, await ReactAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _reader));
        await SetKarmaAsync(_reader, -1);

        using var onPost = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _reader);
        using var onComment = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{comment.Id}/reaction", _reader);

        await AssertTooLowAsync(onPost);
        await AssertTooLowAsync(onComment);
        Assert.Equal(HttpStatusCode.OK, await ReactAsync(HttpMethod.Delete, $"/api/v1/posts/{post.Id}/reaction", _reader));
        Assert.Equal(HttpStatusCode.OK, await ReactAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _other));
    }

    [Fact]
    public async Task NegativeKarmaCreatesNoTopic()
    {
        await SetKarmaAsync(_reader, -3);

        using var refused = await CreateTopicAsync(_reader, "Наука", "science");
        using var created = await CreateTopicAsync(_other, "Наука", "science");

        await AssertTooLowAsync(refused);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task ThresholdsComeFromTheSettingsOfTheRunningHost()
    {
        var post = await SavePostAsync(_author);
        await SetKarmaAsync(_other, 5);
        var configuration = api.Services.GetRequiredService<IConfiguration>();
        configuration[KarmaSettings.ReactThresholdKey] = "5";
        configuration[KarmaSettings.CreateTopicThresholdKey] = "6";
        try
        {
            using var zero = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _reader);
            using var five = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _other);
            using var topic = await CreateTopicAsync(_other, "Кино", "cinema");

            await AssertTooLowAsync(zero);
            Assert.Equal(HttpStatusCode.OK, five.StatusCode);
            await AssertTooLowAsync(topic);
        }
        finally
        {
            configuration[KarmaSettings.ReactThresholdKey] = null;
            configuration[KarmaSettings.CreateTopicThresholdKey] = null;
        }

        using var allowed = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post.Id}/reaction", _reader);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    private static async Task AssertTooLowAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(KarmaProblems.TooLowCode, problem.GetProperty("code").GetString());
        Assert.Equal(KarmaProblems.TooLowDetail, problem.GetProperty("detail").GetString());
    }

    private async Task<KarmaPass> RunAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var pass = await scope.ServiceProvider.GetRequiredService<KarmaCalculator>().RunAsync(Ct);
        Assert.NotNull(pass);
        return pass;
    }

    private async Task<int> KarmaOfAsync(Guid account)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountKarma>().KarmaOfAsync(account, Ct);
    }

    private Task SetKarmaAsync(Guid account, int value) => api.SaveAsync<ReactionsDbContext>(
        new AccountKarmaRow { AccountId = account, Value = value, ComputedAt = api.Time.GetUtcNow() });

    private async Task<Post> SavePostAsync(Guid author)
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(author, Guid.CreateVersion7(now), "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return post;
    }

    private async Task<Comment> SaveCommentAsync(Guid postId, Guid author)
    {
        var comment = Comment.CreateNative(author, postId, parent: null, "Комментарий", api.Time.GetUtcNow());
        await api.SaveAsync<CommentsDbContext>(comment);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return comment;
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

    private async Task<HttpStatusCode> ReactAsync(HttpMethod method, string path, Guid account)
    {
        using var response = await SendAsync(method, path, account);
        return response.StatusCode;
    }

    private async Task<HttpResponseMessage> CreateTopicAsync(Guid account, string name, string nickname)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/topics")
        {
            Content = JsonContent.Create(new { name, nickname, description = (string?)null }),
        };
        request.As(account.ToString("D"));
        return await _client.SendAsync(request, Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid account)
    {
        using var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Put)
        {
            request.Content = new StringContent(
                JsonSerializer.Serialize(new { kind = "like" }), Encoding.UTF8, "application/json");
        }

        request.As(account.ToString("D"));
        return await _client.SendAsync(request, Ct);
    }
}
