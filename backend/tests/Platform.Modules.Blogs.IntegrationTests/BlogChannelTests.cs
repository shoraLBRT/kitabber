using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs.Channels;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E19-04 (FR-TG-1, ADR-0003): a channel linked to a blog. One channel goes to one blog at most, a blog may have
/// several, and a discussion group serves one channel.
/// </summary>
public sealed class BlogChannelTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await api.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task ChannelKeepsItsBlogLinkAndGroup()
    {
        var blog = await BlogAsync();
        var channel = BlogChannel.Link(blog, " -1001234567890 ", new Uri("https://t.me/channel"), api.Time.GetUtcNow());
        channel.ChangeDiscussionGroup("-1009876543210");
        await api.SaveAsync<BlogsDbContext>(channel);

        await using var scope = api.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Channels.SingleAsync(Ct);
        Assert.Equal("-1001234567890", stored.Channel);
        Assert.Equal(blog, stored.SubsiteId);
        Assert.Equal("https://t.me/channel", stored.Url);
        Assert.Equal("-1009876543210", stored.DiscussionGroup);
        Assert.Equal(api.Time.GetUtcNow(), stored.LinkedAt);
    }

    [Fact]
    public async Task ChannelGoesToOneBlogButABlogTakesSeveralChannels()
    {
        var first = await BlogAsync();
        var second = await BlogAsync();
        await api.SaveAsync<BlogsDbContext>(
            BlogChannel.Link(first, "-1001", null, api.Time.GetUtcNow()),
            BlogChannel.Link(first, "-1002", null, api.Time.GetUtcNow()));

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            api.SaveAsync<BlogsDbContext>(BlogChannel.Link(second, "-1001", null, api.Time.GetUtcNow())));
    }

    [Fact]
    public async Task DiscussionGroupServesOneChannel()
    {
        var blog = await BlogAsync();
        var first = BlogChannel.Link(blog, "-1001", null, api.Time.GetUtcNow());
        first.ChangeDiscussionGroup("-1009");
        var second = BlogChannel.Link(blog, "-1002", null, api.Time.GetUtcNow());
        second.ChangeDiscussionGroup("-1009");
        await api.SaveAsync<BlogsDbContext>(first);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => api.SaveAsync<BlogsDbContext>(second));
        Assert.Contains(BlogsDbContext.ChannelDiscussionGroupIndex, error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LinkNeedsAChannelAndABlog()
    {
        var now = DateTimeOffset.UnixEpoch;

        Assert.Throws<ArgumentException>(() => BlogChannel.Link(Guid.CreateVersion7(now), " ", null, now));
        Assert.Throws<ArgumentException>(() => BlogChannel.Link(Guid.Empty, "-1001", null, now));
        var channel = BlogChannel.Link(Guid.CreateVersion7(now), "-1001", null, now);
        channel.ChangeDiscussionGroup(" ");
        Assert.Null(channel.DiscussionGroup);
    }

    private async Task<Guid> BlogAsync()
    {
        var blog = Subsite.CreatePersonal(Guid.CreateVersion7(api.Time.GetUtcNow()), api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(blog);
        return blog.Id;
    }
}
