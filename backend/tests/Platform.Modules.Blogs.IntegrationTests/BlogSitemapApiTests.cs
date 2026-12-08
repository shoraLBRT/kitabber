using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E17-02 (spec.md §6, ADR-0208): the sitemap of blogs and topics is cut into parts and holds only the pages a guest may
/// read and a search engine may index.
/// </summary>
public sealed class BlogSitemapApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private const string _index = "/api/v1/sitemap/blogs";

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
    public async Task OnlyOpenBlogsAndTopicsAreListed()
    {
        var now = api.Time.GetUtcNow();
        var anna = Personal("anna");
        var named = Personal(null);
        var hidden = Personal("hidden_one");
        hidden.SetPrivacy(hiddenProfile: true, showPostsToEveryone: true);
        var closed = Personal("closed_one");
        closed.SetNoIndex(true);
        var frozen = Personal("frozen_one");
        frozen.Freeze(now);
        var erased = Personal("erased_one");
        erased.Erase(now);
        var topic = Subsite.CreateTopic("Книги", "books", Guid.CreateVersion7(), now);
        var hiddenTopic = Subsite.CreateTopic("Скрытая", "concealed", Guid.CreateVersion7(), now);
        hiddenTopic.SetHiddenByAdmin(true);
        await api.SaveAsync<BlogsDbContext>(
            anna, named, hidden, closed, frozen, erased, topic, hiddenTopic, Subsite.CreatePersonal(Guid.CreateVersion7(), now));

        Assert.Equal(1, await PartsAsync());
        Assert.Equal(
            new BlogAddress[] { new(anna.Id, "personal", "anna"), new(named.Id, "personal", null), new(topic.Id, "topic", "books") }
                .OrderBy(a => a.Id),
            (await PartAsync(1)).OrderBy(a => a.Id));
    }

    [Fact]
    public async Task MoreBlogsThanAPartHoldsAreSplitAndANewBlogIsThereAtOnce()
    {
        Assert.Equal(0, await PartsAsync());
        var first = Personal(null);
        await api.SaveAsync<BlogsDbContext>(first);
        Assert.Equal(first.Id, Assert.Single(await PartAsync(1)).Id);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO blogs.subsites
                SELECT (jsonb_populate_record(s, jsonb_build_object(
                    'id', gen_random_uuid(), 'owner_account_id', gen_random_uuid()))).*
                FROM blogs.subsites s, generate_series(1, {BlogSitemapEndpoints.PartSize}) n
                WHERE s.id = {first.Id}
                """,
                Ct);
        }

        Assert.Equal(2, await PartsAsync());
        var one = await PartAsync(1);
        Assert.Equal(BlogSitemapEndpoints.PartSize, one.Count);
        Assert.DoesNotContain(Assert.Single(await PartAsync(2)), one);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public async Task AMissingPartIsNotFound(int number)
    {
        using var response = await _client.GetAsync($"{_index}/{number}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private Subsite Personal(string? nickname)
    {
        var blog = Subsite.CreatePersonal(Guid.CreateVersion7(), api.Time.GetUtcNow());
        blog.Rename("Блог");
        if (nickname is not null)
        {
            blog.SetNickname(nickname);
        }

        return blog;
    }

    private async Task<int> PartsAsync() => (await _client.GetFromJsonAsync<BlogSitemapView>(_index, Ct))!.Parts;

    private async Task<List<BlogAddress>> PartAsync(int number) =>
        (await _client.GetFromJsonAsync<List<BlogAddress>>($"{_index}/{number}", Ct))!;
}
