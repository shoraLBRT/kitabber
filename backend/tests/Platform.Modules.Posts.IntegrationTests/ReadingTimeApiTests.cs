using System.Net.Http.Json;
using System.Text.Json;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-15, ADR-0154: the post and its feed card carry the reading time counted from the body; a short post has 0.
/// </summary>
public sealed class ReadingTimeApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ThePostAndItsCardCarryTheReadingTime()
    {
        var id = await PublishAsync(PostFactory.Body(Words(300), Words(300)));

        var post = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{id}", Ct);
        var card = (await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh", Ct)).GetProperty("items")[0];

        Assert.Equal(3, post.GetProperty("readingMinutes").GetInt32());
        Assert.Equal(id, card.GetProperty("post").GetProperty("id").GetGuid());
        Assert.Equal(3, card.GetProperty("post").GetProperty("readingMinutes").GetInt32());
    }

    [Fact]
    public async Task AShortPostHasNoReadingTime()
    {
        var id = await PublishAsync(PostFactory.Body("Пара слов."));

        var post = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{id}", Ct);

        Assert.Equal(0, post.GetProperty("readingMinutes").GetInt32());
    }

    private static string Words(int count) => string.Join(' ', Enumerable.Repeat("слово", count));

    private async Task<Guid> PublishAsync(string body)
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(Guid.CreateVersion7(now), Guid.CreateVersion7(now.AddSeconds(1)), "Лонгрид", body, now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        return post.Id;
    }
}
