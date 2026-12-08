using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Comments;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts;
using Platform.Modules.Reactions;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E03-11 (FR-ID-5, ADR-0180): on account.deleted the real workers host (in-memory bus) erases the account's data in
/// Posts, Comments and Reactions as the owner chose. With <c>delete</c> every post is purged and every comment becomes a
/// stub; with <c>anonymize</c> the published posts and the comments stay and only the drafts go. Either way the
/// bookmarks, the comment visits and the history of opened posts (E08-10, ADR-0195) are erased, and the data of other
/// accounts stays.
/// </summary>
public sealed class AccountContentErasureTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        _host = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory", "--Media:Storage:Provider", "InMemory",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]).Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<BlogsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Database.MigrateAsync(Ct);
                await scope.ServiceProvider.GetRequiredService<ReactionsDbContext>().Database.MigrateAsync(Ct);
            }

            await _host.StartAsync(Ct);
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }

    [Theory]
    [InlineData(AccountContentFates.Delete)]
    [InlineData(AccountContentFates.Anonymize)]
    public async Task TheContentOfADeletedAccountGoesAsItsOwnerChose(string content)
    {
        var at = DateTimeOffset.UtcNow;
        var account = Guid.CreateVersion7(at.AddDays(-40));
        var other = Guid.CreateVersion7(at.AddDays(-30));
        var blog = Guid.CreateVersion7(at);
        var published = Post.CreateDraft(account, blog, "Опубликованный", Post.EmptyBody, at);
        published.Publish(at);
        var draft = Post.CreateDraft(account, blog, "Черновик", Post.EmptyBody, at);
        var foreign = Post.CreateDraft(other, blog, "Чужой", Post.EmptyBody, at);
        foreign.Publish(at);
        var comment = Comment.CreateNative(account, foreign.Id, null, "Мой комментарий", at);
        // One a moderator deleted keeps its text for the undo (ADR-0225), but not past its author's account.
        var takenDown = Comment.CreateNative(account, foreign.Id, null, "Удалён модератором", at);
        takenDown.TakeDown(at);
        var foreignComment = Comment.CreateNative(other, foreign.Id, null, "Чужой комментарий", at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var posts = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            posts.Posts.AddRange(published, draft, foreign);
            // A co-authorship and the invitations go with the account, the post of the other stays (E07-13, ADR-0232).
            posts.Entry(foreign).Property(p => p.CoAuthorAccountId).CurrentValue = account;
            posts.CoAuthorInvitations.AddRange(
                new CoAuthorInvitation { PostId = published.Id, AccountId = other, InvitedAt = at },
                new CoAuthorInvitation { PostId = Guid.CreateVersion7(at), AccountId = account, InvitedAt = at },
                new CoAuthorInvitation { PostId = Guid.CreateVersion7(at), AccountId = other, InvitedAt = at });
            posts.ViewedPosts.AddRange(
                new ViewedPost { AccountId = account, PostId = foreign.Id, ViewedAt = at },
                new ViewedPost { AccountId = other, PostId = foreign.Id, ViewedAt = at });
            await posts.SaveChangesAsync(Ct);
            var comments = scope.ServiceProvider.GetRequiredService<CommentsDbContext>();
            comments.Comments.AddRange(comment, takenDown, foreignComment);
            comments.Visits.AddRange(
                new CommentVisit { AccountId = account, PostId = foreign.Id, VisitedAt = at },
                new CommentVisit { AccountId = other, PostId = foreign.Id, VisitedAt = at });
            await comments.SaveChangesAsync(Ct);
            var reactions = scope.ServiceProvider.GetRequiredService<ReactionsDbContext>();
            reactions.Bookmarks.AddRange(
                Bookmark.Put(ReactionTarget.Post, foreign.Id, foreign.Id, account, other, at),
                Bookmark.Put(ReactionTarget.Post, foreign.Id, foreign.Id, other, other, at));
            await reactions.SaveChangesAsync(Ct);
        }

        await _host.Services.GetRequiredService<IBus>()
            .Publish(new AccountDeleted(account, at) { Content = content }, Ct);

        await UntilAsync(async services =>
            !await services.GetRequiredService<ReactionsDbContext>().Bookmarks.AnyAsync(b => b.AccountId == account, Ct)
            && !await services.GetRequiredService<CommentsDbContext>().Visits.AnyAsync(v => v.AccountId == account, Ct)
            && !await services.GetRequiredService<PostsDbContext>().ViewedPosts.AnyAsync(v => v.AccountId == account, Ct)
            && await services.GetRequiredService<PostsDbContext>().Posts.IgnoreQueryFilters()
                .AnyAsync(p => p.Id == draft.Id && p.DeletedAt != null, Ct));

        await using var check = _host.Services.CreateAsyncScope();
        var storedPosts = check.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.IgnoreQueryFilters().AsNoTracking();
        var storedComments = check.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments.IgnoreQueryFilters().AsNoTracking();
        var keptDraft = await storedPosts.SingleAsync(p => p.Id == draft.Id, Ct);
        Assert.Null(keptDraft.Title);
        var kept = await storedPosts.SingleAsync(p => p.Id == foreign.Id, Ct);
        Assert.Equal((null, null, "Чужой"), (kept.DeletedAt, kept.CoAuthorAccountId, kept.Title));
        var invitation = Assert.Single(await check.ServiceProvider.GetRequiredService<PostsDbContext>()
            .CoAuthorInvitations.AsNoTracking().ToListAsync(Ct));
        Assert.Equal(other, invitation.AccountId);
        Assert.NotEqual(published.Id, invitation.PostId);
        Assert.Equal("Чужой комментарий", (await storedComments.SingleAsync(c => c.Id == foreignComment.Id, Ct)).Text);
        Assert.True(await check.ServiceProvider.GetRequiredService<ReactionsDbContext>().Bookmarks.AnyAsync(b => b.AccountId == other, Ct));
        Assert.True(await check.ServiceProvider.GetRequiredService<PostsDbContext>().ViewedPosts.AnyAsync(v => v.AccountId == other, Ct));

        var post = await UntilPostAsync(published.Id, content);
        var own = await storedComments.SingleAsync(c => c.Id == comment.Id, Ct);
        Assert.Equal(
            content == AccountContentFates.Delete ? null : "Удалён модератором",
            (await storedComments.SingleAsync(c => c.Id == takenDown.Id, Ct)).ModeratedText);
        if (content == AccountContentFates.Delete)
        {
            Assert.NotNull(post.DeletedAt);
            Assert.Null(post.Title);
            Assert.NotNull(own.DeletedAt);
            Assert.Equal(string.Empty, own.Text);
        }
        else
        {
            Assert.Null(post.DeletedAt);
            Assert.Equal("Опубликованный", post.Title);
            Assert.Null(own.DeletedAt);
            Assert.Equal("Мой комментарий", own.Text);
        }
    }

    // The comments of the delete fate are erased by their own queue: wait for them as well.
    private async Task<Post> UntilPostAsync(Guid postId, string content)
    {
        await UntilAsync(async services => content != AccountContentFates.Delete
            || await services.GetRequiredService<CommentsDbContext>().Comments.IgnoreQueryFilters()
                .AnyAsync(c => c.DeletedAt != null && c.ModeratedAt == null, Ct));
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == postId, Ct);
    }

    private async Task UntilAsync(Func<IServiceProvider, Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                if (await condition(scope.ServiceProvider))
                {
                    return;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the data was not erased in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
