using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-07 (FR-MOD, ADR-0191) on a real database: an admin blocks a post on a request of an authority with its ground;
/// the post answers 451 with a placeholder that names who asked to everyone, its author too, and leaves the feeds and
/// the search; the ground is written to the journal and told to the author; lifting brings the post back; its
/// comments, its cards embedded in other posts and the link cards that lead to it (#624, #721), its reposts and its bookmarks go
/// with it and come back (#563); the right is an admin's, and a ground without who asked or the document is refused.
/// </summary>
public sealed class LegalBlockApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private const string _authority = "Роскомнадзор";
    private const string _document = "Требование № 123-45 от 01.12.2026";

    private const string _title = "Материал о птицах";
    private const string _commentText = "Комментарий о воронах";
    private const string _description = "Описание материала о птицах";

    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _admin;
    private Guid _user;

    private static readonly JsonSerializerOptions _readable = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "legal-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "legal-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(3, "legal-admin@example.com");
        _user = await SaveConfirmedAccountAsync(4, "legal-user@example.com");
        await api.SaveAsync<BlogsDbContext>(
            Subsite.CreatePersonal(_author, api.Time.GetUtcNow()), Subsite.CreatePersonal(_user, api.Time.GetUtcNow()));
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ABlockedPostAnswers451ToEveryoneAndLeavesTheFeedsAndTheSearchUntilLifted()
    {
        var id = await PublishedAsync();

        using (var put = await BlockAsync(id, _admin, _authority, _document, "  Решение суда  "))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
            var sanction = await put.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(("legal_block", "illegal", _authority, _document, "Решение суда"), (
                sanction.GetProperty("kind").GetString(),
                sanction.GetProperty("reason").GetString(),
                sanction.GetProperty("authority").GetString(),
                sanction.GetProperty("document").GetString(),
                sanction.GetProperty("note").GetString()));
        }

        foreach (var reader in new Guid?[] { null, _user, _author })
        {
            using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", reader);
            Assert.Equal(HttpStatusCode.UnavailableForLegalReasons, read.StatusCode);
            var problem = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal((PostEndpoints.LegalBlockCode, _authority), (
                problem.GetProperty("code").GetString(), problem.GetProperty("authority").GetString()));
            // The placeholder names who asked, not the document: that stays in the journal.
            Assert.DoesNotContain("123-45", await read.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(id, await FreshFeedAsync());
        Assert.Contains(id, await HiddenFromSearchAsync());
        using (var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/legal-blocks", _admin))
        {
            Assert.Equal(id, Assert.Single((await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray())
                .GetProperty("postId").GetGuid());
        }

        using (var again = await BlockAsync(id, _admin, _authority, _document))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }

        using (var lift = await SendAsync(HttpMethod.Delete, BlockPath(id), _admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        using (var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        Assert.Contains(id, await FreshFeedAsync());
        Assert.DoesNotContain(id, await HiddenFromSearchAsync());
        using (var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/legal-blocks", _admin))
        {
            Assert.Empty((await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray());
        }
    }

    // #563: the comments answer as the post does, at every address that names the post or a comment.
    [Fact]
    public async Task TheCommentsOfABlockedPostAnswer451ToEveryoneUntilLifted()
    {
        var id = await PublishedAsync();
        var comment = await CommentedAsync(id, _user, _commentText);
        var paths = new[]
        {
            $"/api/v1/posts/{id}/comments", $"/api/v1/comments/{comment}/branch", $"/api/v1/comments/{comment}/place",
        };
        var own = new[] { $"/api/v1/posts/{id}/comments/mine", $"/api/v1/posts/{id}/participants" };
        (await BlockAsync(id, _admin, _authority, _document)).Dispose();

        foreach (var reader in new Guid?[] { null, _user, _author, _moderator, _admin })
        {
            foreach (var path in reader is null ? paths : [.. paths, .. own])
            {
                using var read = await SendAsync(HttpMethod.Get, path, reader);
                await AssertBlockedAsync(read);
            }
        }

        using (var visit = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/comments/visit", _user))
        {
            await AssertBlockedAsync(visit);
        }

        using (var written = await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{id}/comments", _moderator, $$"""{"text": "Ответ", "parentId": "{{comment}}"}"""))
        {
            await AssertBlockedAsync(written);
        }

        using (var edited = await SendAsync(HttpMethod.Patch, $"/api/v1/comments/{comment}", _user, """{"text": "Иначе"}"""))
        {
            await AssertBlockedAsync(edited);
        }

        (await SendAsync(HttpMethod.Delete, BlockPath(id), _admin)).Dispose();
        foreach (var path in paths.Concat(own))
        {
            using var read = await SendAsync(HttpMethod.Get, path, _author);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        Assert.Contains(_commentText, await TextAsync(paths[0], null), StringComparison.Ordinal);
    }

    // A draft is not there for its readers, blocked or not: the comments answer 404, as the post does.
    [Fact]
    public async Task TheCommentsOfABlockedPostTakenOffAreNotFound()
    {
        var id = await PublishedAsync();
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _author)).Dispose();
        (await BlockAsync(id, _admin, _authority, _document)).Dispose();

        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}/comments", null);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
    }

    // #563: the lists that show a comment with the title of its post, one of them from a cache filled before the block.
    [Fact]
    public async Task TheListsOfCommentsLeaveOutThoseOfABlockedPostUntilLifted()
    {
        var id = await PublishedAsync();
        var comment = await CommentedAsync(id, _user, _commentText);
        await OkAsync(HttpMethod.Put, $"/api/v1/comments/{comment}/reaction", _moderator, """{"kind": "heart"}""");
        await OkAsync(HttpMethod.Put, $"/api/v1/comments/{comment}/bookmark", _moderator);
        var blog = (await JsonAsync($"/api/v1/profiles/by-account/{_user}", null)).GetProperty("id").GetGuid();
        var lists = new (string Path, Guid? Reader)[]
        {
            ("/api/v1/comments/popular", null), ($"/api/v1/comments/blogs/{blog}", null),
            ("/api/v1/comments/bookmarks", _moderator),
        };
        foreach (var (path, reader) in lists)
        {
            Assert.Contains(_commentText, await TextAsync(path, reader), StringComparison.Ordinal);
        }

        (await BlockAsync(id, _admin, _authority, _document)).Dispose();

        foreach (var (path, reader) in lists)
        {
            var text = await TextAsync(path, reader);
            Assert.DoesNotContain(_commentText, text, StringComparison.Ordinal);
            Assert.DoesNotContain(_title, text, StringComparison.Ordinal);
        }

        (await SendAsync(HttpMethod.Delete, BlockPath(id), _admin)).Dispose();
        foreach (var (path, reader) in lists)
        {
            Assert.Contains(_commentText, await TextAsync(path, reader), StringComparison.Ordinal);
        }
    }

    // #563, ADR-0160: the card in someone else's post, on its page, in a feed cached before the block, in a draft and in
    // the bookmarks; a post only kept out of the feeds keeps its card, as it keeps its address.
    [Fact]
    public async Task TheEmbeddedCardOfABlockedPostIsHiddenUntilLifted()
    {
        var id = await PublishedAsync();
        var excluded = await PublishedAsync();
        await OkAsync(
            HttpMethod.Post, $"/api/v1/moderation/posts/{excluded}/sanctions/feed_exclusion", _moderator,
            """{"reason": "spam"}""");
        var host = await PublishedAsync(_user, "Хост", EmbedBody(id, excluded));
        await OkAsync(HttpMethod.Put, $"/api/v1/posts/{host}/bookmark", _moderator);
        await AssertCardsAsync("shown");

        (await BlockAsync(id, _admin, _authority, _document)).Dispose();
        await AssertCardsAsync("hidden");

        (await SendAsync(HttpMethod.Delete, BlockPath(id), _admin)).Dispose();
        await AssertCardsAsync("shown");

        async Task AssertCardsAsync(string state)
        {
            using var draft = await SendAsync(
                HttpMethod.Post, "/api/v1/posts", _user,
                $$"""{"blogId": null, "title": "Черновик", "body": {{EmbedBody(id, excluded)}}}""");
            foreach (var view in new[]
            {
                await JsonAsync($"/api/v1/posts/{host}", null),
                await JsonAsync($"/api/v1/posts/{host}", _user),
                (await JsonAsync("/api/v1/feeds/fresh?limit=50", null)).GetProperty("items").EnumerateArray()
                    .Select(i => i.GetProperty("post")).Single(p => p.GetProperty("id").GetGuid() == host),
                (await JsonAsync("/api/v1/feeds/bookmarks", _moderator)).GetProperty("items")[0]
                    .GetProperty("card").GetProperty("post"),
                await draft.Content.ReadFromJsonAsync<JsonElement>(Ct),
            })
            {
                var cards = view.GetProperty("embeddedPosts");
                var card = cards.GetProperty(id.ToString());
                Assert.Equal(state, card.GetProperty("state").GetString());
                Assert.Equal(state == "shown" ? _title : null, card.GetProperty("title").GetString());
                Assert.Equal(state == "shown" ? "Текст." : "", card.GetProperty("excerpt").GetString());
                Assert.Equal("shown", cards.GetProperty(excluded.ToString()).GetProperty("state").GetString());
            }
        }
    }

    // #624: a link card that leads to a post of the platform keeps the post's title from when it was saved; while the post
    // is blocked the reader gets the block as the embedded card «Пост недоступен», on the page, in a feed cached before the
    // block, in a draft and in the bookmarks; lifting the block brings the card back. #721: so does a link card that leads
    // to a repost of the blocked post, a deleted one too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALinkCardOfABlockedPostIsHiddenUntilLifted(bool toRepost)
    {
        var original = await PublishedAsync();
        var id = original;
        if (toRepost)
        {
            using var reposted = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{original}/reposts", _user, "{}");
            Assert.Equal(HttpStatusCode.Created, reposted.StatusCode);
            id = (await reposted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        }

        var url = $"https://kitabber.test/@legal-author/{id}-material-o-pticah";
        api.Services.GetRequiredService<FakeLinkPreviewFetcher>().Set(
            new(url, "kitabber.test", _title, _description, "Сайт", null, null, null, null));
        var host = await PublishedAsync(_user, "Хост", LinkBody(url));
        await OkAsync(HttpMethod.Put, $"/api/v1/posts/{host}/bookmark", _moderator);
        await AssertCardsAsync(blocked: false);

        (await BlockAsync(original, _admin, _authority, _document)).Dispose();
        await AssertCardsAsync(blocked: true);
        if (toRepost)
        {
            await OkAsync(HttpMethod.Delete, $"/api/v1/posts/{id}", _user);
            await AssertCardsAsync(blocked: true);
        }

        (await SendAsync(HttpMethod.Delete, BlockPath(original), _admin)).Dispose();
        await AssertCardsAsync(blocked: false);

        async Task AssertCardsAsync(bool blocked)
        {
            using var draft = await SendAsync(
                HttpMethod.Post, "/api/v1/posts", _user,
                $$"""{"blogId": null, "title": "Черновик", "body": {{LinkBody(url)}}}""");
            foreach (var view in new[]
            {
                await JsonAsync($"/api/v1/posts/{host}", null),
                await JsonAsync($"/api/v1/posts/{host}", _user),
                (await JsonAsync("/api/v1/feeds/fresh?limit=50", null)).GetProperty("items").EnumerateArray()
                    .Select(i => i.GetProperty("post")).Single(p => p.GetProperty("id").GetGuid() == host),
                (await JsonAsync("/api/v1/feeds/bookmarks", _moderator)).GetProperty("items")[0]
                    .GetProperty("card").GetProperty("post"),
                await draft.Content.ReadFromJsonAsync<JsonElement>(Ct),
            })
            {
                var blocks = view.GetProperty("body").GetProperty("blocks");
                if (blocked)
                {
                    Assert.All(blocks.EnumerateArray(), b => Assert.Equal(
                        ("embeddedPost", id),
                        (b.GetProperty("type").GetString(), b.GetProperty("data").GetProperty("post").GetGuid())));
                    Assert.Equal(
                        "hidden",
                        view.GetProperty("embeddedPosts").GetProperty(id.ToString()).GetProperty("state").GetString());
                    var text = JsonSerializer.Serialize(view, _readable);
                    Assert.DoesNotContain(_title, text, StringComparison.Ordinal);
                    Assert.DoesNotContain(_description, text, StringComparison.Ordinal);
                }
                else
                {
                    Assert.Equal(
                        ("link", _title, "embed", _title),
                        (blocks[0].GetProperty("type").GetString(),
                            blocks[0].GetProperty("data").GetProperty("title").GetString(),
                            blocks[1].GetProperty("type").GetString(),
                            blocks[1].GetProperty("data").GetProperty("title").GetString()));
                }
            }
        }
    }

    // #721: the author who edits the host post during the block gets the placeholders, never the card, and what is saved from
    // them is the link cards as they were, in a published post and in a draft, even when the block is lifted before the save.
    [Fact]
    public async Task SavingAPostDuringABlockKeepsItsHiddenLinkCards()
    {
        var id = await PublishedAsync();
        var url = $"https://kitabber.test/@legal-author/{id}-material-o-pticah";
        api.Services.GetRequiredService<FakeLinkPreviewFetcher>().Set(
            new(url, "kitabber.test", _title, _description, "Сайт", null, null, null, null));
        var published = await PublishedAsync(_user, "Хост", LinkBody(url));
        using var created = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", _user,
            $$"""{"blogId": null, "title": "Черновик", "body": {{LinkBody(url)}}}""");
        var draft = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        Guid[] hosts = [published, draft];
        var before = new Dictionary<Guid, List<string>>();
        foreach (var host in hosts)
        {
            before[host] = await BlocksAsync(host);
            Assert.Equal(2, before[host].Count);
        }

        (await BlockAsync(id, _admin, _authority, _document)).Dispose();
        var opened = new Dictionary<Guid, List<string>>();
        foreach (var host in hosts)
        {
            opened[host] = await BlocksAsync(host);
            var answer = await SaveAsync(host, opened[host], "Правка во время блокировки.");
            Assert.All(
                answer.GetProperty("body").GetProperty("blocks").EnumerateArray().Take(2),
                b => Assert.Equal("embeddedPost", b.GetProperty("type").GetString()));
            var text = JsonSerializer.Serialize(answer, _readable);
            Assert.DoesNotContain(_title, text, StringComparison.Ordinal);
            Assert.DoesNotContain(_description, text, StringComparison.Ordinal);
        }

        (await SendAsync(HttpMethod.Delete, BlockPath(id), _admin)).Dispose();
        foreach (var host in hosts)
        {
            Assert.Equal(before[host], (await BlocksAsync(host)).Take(2));

            // The editor was opened during the block and saves after it.
            await SaveAsync(host, opened[host], "Правка после снятия.");
            var after = await BlocksAsync(host);
            Assert.Equal(before[host], after.Take(2));
            Assert.Contains("Правка после снятия.", JsonDocument.Parse(after[2]).RootElement
                .GetProperty("data").GetProperty("text").GetString(), StringComparison.Ordinal);

            // A card the author removed stays removed.
            await SaveAsync(host, [opened[host][1]], "Без первой карточки.");
            Assert.Equal(before[host][1], (await BlocksAsync(host))[0]);
        }

        async Task<List<string>> BlocksAsync(Guid host) =>
            [.. (await JsonAsync($"/api/v1/posts/{host}", _user)).GetProperty("body").GetProperty("blocks")
                .EnumerateArray().Select(b => b.GetRawText())];

        async Task<JsonElement> SaveAsync(Guid host, IEnumerable<string> blocks, string added)
        {
            var paragraph = $$$"""{"id": "p0", "type": "paragraph", "data": {"text": "{{{added}}}"}}""";
            var body = $$"""{"version": 1, "blocks": [{{string.Join(", ", blocks.Append(paragraph))}}]}""";
            using var saved = await SendAsync(
                HttpMethod.Put, $"/api/v1/posts/{host}", _user, $$"""{"blogId": null, "title": "Хост", "body": {{body}}}""");
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            return await saved.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    }

    // #563: what carries the post or stands for it — its reposts, its bookmark, the reader's list of hidden posts — and
    // what is written to it.
    [Fact]
    public async Task TheRepostsTheBookmarkAndTheReactionsOfABlockedPostGoUntilLifted()
    {
        var id = await PublishedAsync();
        Guid repost;
        using (var reposted = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/reposts", _user, """{"text": "Смотрите"}"""))
        {
            Assert.Equal(HttpStatusCode.Created, reposted.StatusCode);
            repost = (await reposted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        }

        await OkAsync(HttpMethod.Put, $"/api/v1/posts/{id}/bookmark", _user);
        await OkAsync(HttpMethod.Put, $"/api/v1/preferences/me/hidden/posts/{id}", _moderator);
        (await BlockAsync(id, _admin, _authority, _document)).Dispose();

        foreach (var path in new[] { $"/api/v1/posts/{repost}", $"/api/v1/posts/{id}/reposts", $"/api/v1/posts/{repost}/comments" })
        {
            using var read = await SendAsync(HttpMethod.Get, path, null);
            await AssertBlockedAsync(read);
        }

        using (var again = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/reposts", _moderator, "{}"))
        {
            await AssertBlockedAsync(again);
        }

        using (var reply = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", _user,
            $$"""{"blogId": null, "title": "Ответ", "body": {{PostFactory.Body("Ответ.")}}, "replyToPostId": "{{id}}"}"""))
        {
            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        }

        using (var reaction = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}/reaction", _user, """{"kind": "heart"}"""))
        {
            Assert.Equal(HttpStatusCode.NotFound, reaction.StatusCode);
        }

        Assert.Equal(
            JsonValueKind.Null,
            Assert.Single((await JsonAsync("/api/v1/feeds/bookmarks", _user)).GetProperty("items").EnumerateArray())
                .GetProperty("card").ValueKind);
        Assert.DoesNotContain(_title, await TextAsync("/api/v1/preferences/me/hidden", _moderator), StringComparison.Ordinal);

        (await SendAsync(HttpMethod.Delete, BlockPath(id), _admin)).Dispose();
        await OkAsync(HttpMethod.Get, $"/api/v1/posts/{repost}", null);
        await OkAsync(HttpMethod.Get, $"/api/v1/posts/{id}/reposts", null);
        await OkAsync(HttpMethod.Put, $"/api/v1/posts/{id}/reaction", _user, """{"kind": "heart"}""");
        Assert.Contains(_title, await TextAsync("/api/v1/feeds/bookmarks", _user), StringComparison.Ordinal);
        Assert.Contains(_title, await TextAsync("/api/v1/preferences/me/hidden", _moderator), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheGroundIsWrittenToTheJournal()
    {
        var id = await PublishedAsync();
        (await BlockAsync(id, _admin, _authority, _document)).Dispose();
        (await SendAsync(HttpMethod.Delete, BlockPath(id), _admin)).Dispose();

        using var response = await SendAsync(
            HttpMethod.Get, $"/api/v1/moderation/journal?postId={id}&kind=legal_block", _admin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var journal = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToList();
        Assert.Equal(["lifted", "applied"], journal.Select(e => e.GetProperty("action").GetString()));
        var applied = journal[1];
        Assert.Equal((_admin, _author, "illegal", _authority, _document), (
            applied.GetProperty("actorAccountId").GetGuid(),
            applied.GetProperty("authorAccountId").GetGuid(),
            applied.GetProperty("reason").GetString(),
            applied.GetProperty("authority").GetString(),
            applied.GetProperty("document").GetString()));
    }

    [Fact]
    public async Task OnlyAnAdminBlocksAndLiftsAndListsTheBlocks()
    {
        var id = await PublishedAsync();

        foreach (var (account, status) in new[]
        {
            ((Guid?)null, HttpStatusCode.Unauthorized), (_user, HttpStatusCode.Forbidden),
            (_moderator, HttpStatusCode.Forbidden),
        })
        {
            using var put = await BlockAsync(id, account, _authority, _document);
            Assert.Equal(status, put.StatusCode);
            using var lift = await SendAsync(HttpMethod.Delete, BlockPath(id), account);
            Assert.Equal(status, lift.StatusCode);
            using var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/legal-blocks", account);
            Assert.Equal(status, list.StatusCode);
        }

        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var missing = await SendAsync(HttpMethod.Delete, BlockPath(id), _admin);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var none = await BlockAsync(Guid.CreateVersion7(), _admin, _authority, _document);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    [Fact]
    public async Task AGroundWithoutWhoAskedOrTheDocumentIsRefused()
    {
        var id = await PublishedAsync();

        using var response = await BlockAsync(id, _admin, "  ", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("authority", out _));
        Assert.True(errors.TryGetProperty("document", out _));
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task TheAuthorIsToldOfTheBlockWithItsGround()
    {
        var sanctioned = new ConcurrentQueue<PostSanctioned>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"legal-block-tests-{Guid.NewGuid():N}",
            (_, e) => e.Handler<PostSanctioned>(c =>
            {
                sanctioned.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            var id = await PublishedAsync();
            (await BlockAsync(id, _admin, _authority, _document)).Dispose();

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (sanctioned.IsEmpty && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }

            var put = Assert.Single(sanctioned);
            Assert.Equal(
                (id, _author, "legal_block", "Запрещённое законом", $"Требование: {_authority}, {_document}.", "3"),
                (put.PostId, put.AuthorAccountId, put.Kind, put.Reason, put.Note, put.Rule));
        }
        finally
        {
            await endpoint.StopAsync(Ct);
        }
    }

    private static async Task AssertBlockedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnavailableForLegalReasons, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((PostEndpoints.LegalBlockCode, _authority), (
            problem.GetProperty("code").GetString(), problem.GetProperty("authority").GetString()));
        Assert.DoesNotContain(_commentText, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private static string EmbedBody(params Guid[] posts) => JsonSerializer.Serialize(new
    {
        version = 1,
        blocks = posts.Select((post, i) => new { id = $"e{i}", type = "embeddedPost", data = new { post } }),
    });

    // A link card (ADR-0144) and an embed shown as a card (ADR-0140), both leading to the post at the address.
    private static string LinkBody(string url) => JsonSerializer.Serialize(new
    {
        version = 1,
        blocks = new object[]
        {
            new { id = "l0", type = "link", data = new { url, title = "", description = "", siteName = "", image = "" } },
            new { id = "l1", type = "embed", data = new { service = "link", id = "", url, title = _title, caption = "" } },
        },
    });

    private async Task<Guid> CommentedAsync(Guid post, Guid by, string text)
    {
        using var created = await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{post}/comments", by, JsonSerializer.Serialize(new { text }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task OkAsync(HttpMethod method, string path, Guid? by, string? content = null)
    {
        using var response = await SendAsync(method, path, by, content);
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {response.StatusCode}");
    }

    private async Task<JsonElement> JsonAsync(string path, Guid? reader)
    {
        using var response = await SendAsync(HttpMethod.Get, path, reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    // The strings of the answer as they read: the JSON itself may escape Cyrillic.
    private async Task<string> TextAsync(string path, Guid? reader) =>
        JsonSerializer.Serialize(await JsonAsync(path, reader), _readable);

    private static string BlockPath(Guid post) => $"/api/v1/moderation/posts/{post}/legal-block";

    private async Task<HttpResponseMessage> BlockAsync(
        Guid post, Guid? by, string? authority, string? document, string? note = null) =>
        await SendAsync(HttpMethod.Post, BlockPath(post), by, JsonSerializer.Serialize(new { authority, document, note }));

    private async Task<IReadOnlyCollection<Guid>> HiddenFromSearchAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHeldContent>().HeldPostsAsync(Ct);
    }

    private async Task GrantAsync(Guid account, string role)
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO identity.account_roles (account_id, role, granted_at) VALUES (@a, @r, now())", connection);
        insert.Parameters.AddWithValue("a", account);
        insert.Parameters.AddWithValue("r", role);
        await insert.ExecuteNonQueryAsync(Ct);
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

    private Task<Guid> PublishedAsync() => PublishedAsync(_author, _title, PostFactory.Body("Текст."));

    private async Task<Guid> PublishedAsync(Guid author, string title, string body)
    {
        var input = $$"""{"blogId": null, "title": "{{title}}", "body": {{body}}}""";
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", author);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        return id;
    }

    private async Task<List<Guid>> FreshFeedAsync() =>
        [.. (await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh?limit=50", Ct)).GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account, string? content = null)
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
