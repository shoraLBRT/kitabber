using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// #367 (ADR-0054): the tree of comments and a branch carry their authors' personal blogs, so a page with a thousand
/// different authors reads their names and avatars with the one request of the tree. A frozen or erased profile, a
/// guest comment and a deleted stub name no author.
/// </summary>
public sealed class CommentAuthorsApiTests(CommentsApi api) : IClassFixture<CommentsApi>, IAsyncLifetime
{
    private const int _authorCount = 1000;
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
    public async Task TreeOfAThousandAuthorsCarriesEveryAuthorOnce()
    {
        var now = api.Time.GetUtcNow();
        var owner = Guid.CreateVersion7();
        var ownerBlog = Subsite.CreatePersonal(owner, now);
        var post = Post.CreateDraft(owner, ownerBlog.Id, "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        var blogs = new List<object> { ownerBlog };
        var comments = new List<object>();
        for (var n = 0; n < _authorCount; n++)
        {
            var author = Guid.CreateVersion7();
            var blog = Subsite.CreatePersonal(author, now);
            blog.Rename($"Автор {n}");
            blogs.Add(blog);
            var root = Comment.CreateNative(author, post.Id, null, $"Комментарий {n}", now.AddMilliseconds(n));
            comments.Add(root);
            if (n == 0)
            {
                // The same author twice is named once.
                comments.Add(Comment.CreateNative(author, post.Id, root, "Ответ себе", now.AddMilliseconds(n)));
            }
        }

        await api.SaveAsync<BlogsDbContext>([.. blogs]);
        await api.SaveAsync<PostsDbContext>(post);
        await api.SaveAsync<CommentsDbContext>([.. comments]);

        var tree = await GetAsync($"/api/v1/posts/{post.Id}/comments");

        Assert.Equal(_authorCount + 1, tree.GetProperty("comments").GetArrayLength());
        var authors = tree.GetProperty("authors").EnumerateArray().ToList();
        Assert.Equal(_authorCount, authors.Count);
        Assert.Equal(_authorCount, authors.Select(a => a.GetProperty("accountId").GetGuid()).Distinct().Count());
        var commented = tree.GetProperty("comments").EnumerateArray()
            .Select(c => c.GetProperty("authorAccountId").GetGuid()).ToHashSet();
        Assert.All(authors, a => Assert.Contains(a.GetProperty("accountId").GetGuid(), commented));
        var first = authors.Single(a => a.GetProperty("name").GetString() == "Автор 0");
        Assert.Equal(((Subsite)blogs[1]).Id, first.GetProperty("id").GetGuid());
        Assert.Equal(0, first.GetProperty("avatarSources").GetArrayLength());
    }

    [Fact]
    public async Task ClosedProfilesGuestsAndStubsNameNoAuthorInATreeOrABranch()
    {
        var now = api.Time.GetUtcNow();
        var owner = Guid.CreateVersion7();
        var ownerBlog = Subsite.CreatePersonal(owner, now);
        var post = Post.CreateDraft(owner, ownerBlog.Id, "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        var (anna, frozen, erased, gone, noBlog) =
            (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var annaBlog = Subsite.CreatePersonal(anna, now);
        annaBlog.Rename("Анна");
        var frozenBlog = Subsite.CreatePersonal(frozen, now);
        frozenBlog.Rename("Замороженный");
        frozenBlog.Freeze(now);
        var erasedBlog = Subsite.CreatePersonal(erased, now);
        erasedBlog.Erase(now);
        var goneBlog = Subsite.CreatePersonal(gone, now);
        goneBlog.Rename("Удалил комментарий");
        await api.SaveAsync<BlogsDbContext>(ownerBlog, annaBlog, frozenBlog, erasedBlog, goneBlog);
        await api.SaveAsync<PostsDbContext>(post);

        var stub = Comment.CreateNative(gone, post.Id, null, "Будет удалён", now);
        stub.Delete(now);
        var reply = Comment.CreateNative(anna, post.Id, stub, "Ответ", now.AddSeconds(1));
        var guest = Comment.CreateGuest(
            post.Id,
            null,
            new GuestAuthor("Гость", null),
            new CommentSource("channel", "1", null, now),
            "Из канала",
            now.AddSeconds(2));
        await api.SaveAsync<CommentsDbContext>(
            stub,
            reply,
            guest,
            Comment.CreateNative(frozen, post.Id, null, "Заморожен", now.AddSeconds(3)),
            Comment.CreateNative(erased, post.Id, null, "Стёрт", now.AddSeconds(4)),
            Comment.CreateNative(noBlog, post.Id, null, "Без блога", now.AddSeconds(5)));

        var tree = await GetAsync($"/api/v1/posts/{post.Id}/comments");
        var branch = await GetAsync($"/api/v1/comments/{stub.Id}/branch");

        Assert.Equal([anna], AuthorsOf(tree));
        Assert.Equal([anna], AuthorsOf(branch));
        Assert.Equal("Анна", tree.GetProperty("authors")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task BlogCommentsPageCarriesTheAuthorsItShowsWithoutClosedProfiles()
    {
        var now = api.Time.GetUtcNow();
        var (anna, boris, frozen) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var annaBlog = Subsite.CreatePersonal(anna, now);
        annaBlog.Rename("Анна");
        var borisBlog = Subsite.CreatePersonal(boris, now);
        borisBlog.Rename("Борис");
        var frozenBlog = Subsite.CreatePersonal(frozen, now);
        frozenBlog.Rename("Замороженный");
        frozenBlog.Freeze(now);
        var topic = Subsite.CreateTopic("Игры", "games724", anna, now);
        var post = Post.CreateDraft(anna, topic.Id, "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        await api.SaveAsync<BlogsDbContext>(annaBlog, borisBlog, frozenBlog, topic);
        await api.SaveAsync<PostsDbContext>(post);
        await api.SaveAsync<CommentsDbContext>(
            Comment.CreateNative(boris, post.Id, null, "Старый", now),
            Comment.CreateNative(frozen, post.Id, null, "Заморожен", now.AddSeconds(1)),
            Comment.CreateNative(anna, post.Id, null, "Новый", now.AddSeconds(2)),
            Comment.CreateNative(anna, post.Id, null, "Ещё новее", now.AddSeconds(3)));

        var first = await GetAsync($"/api/v1/comments/blogs/{topic.Id}?limit=3");
        var cursor = Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!);
        var second = await GetAsync($"/api/v1/comments/blogs/{topic.Id}?limit=3&cursor={cursor}");

        // The frozen author's comment stays, unnamed; Boris, whose comment is on the next page, is named only there.
        Assert.Equal(3, first.GetProperty("items").GetArrayLength());
        Assert.Equal([anna], AuthorsOf(first));
        Assert.Equal("Анна", first.GetProperty("authors")[0].GetProperty("name").GetString());
        Assert.Equal([boris], AuthorsOf(second));
    }

    private static Guid[] AuthorsOf(JsonElement tree) =>
        [.. tree.GetProperty("authors").EnumerateArray().Select(a => a.GetProperty("accountId").GetGuid())];

    private async Task<JsonElement> GetAsync(string path)
    {
        using var response = await _client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
