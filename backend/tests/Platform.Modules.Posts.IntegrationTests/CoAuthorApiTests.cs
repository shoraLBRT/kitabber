using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Moderation.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-13 (FR-POST, ADR-0232): the author of a published post invites a co-author, who is shown, has the post in their
/// blog and edits its title and text only after accepting. Everything else stays the author's.
/// </summary>
public sealed class CoAuthorApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _authorBlog;
    private Guid _boris;
    private Guid _borisBlog;
    private Guid _vera;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        (_author, _authorBlog) = await PersonAsync("anna");
        (_boris, _borisBlog) = await PersonAsync("boris");
        (_vera, _) = await PersonAsync("vera");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheInvitedPersonIsShownAsTheCoAuthorOnlyAfterAccepting()
    {
        var post = await PublishedAsync();

        var invited = await OkAsync(await InviteAsync(post, "@Boris"));
        Assert.False(invited.GetProperty("coAuthorInvitation").GetProperty("forReader").GetBoolean());
        Assert.Equal("boris", invited.GetProperty("coAuthorInvitation").GetProperty("person").GetProperty("nickname").GetString());

        // No one but the two of them learns of the invitation, and the post is not in the other blog yet.
        Assert.True((await PostAsync(post, _boris)).GetProperty("coAuthorInvitation").GetProperty("forReader").GetBoolean());
        foreach (var reader in new Guid?[] { _vera, null })
        {
            var view = await PostAsync(post, reader);
            Assert.Equal(JsonValueKind.Null, view.GetProperty("coAuthorInvitation").ValueKind);
            Assert.Equal(JsonValueKind.Null, view.GetProperty("coAuthor").ValueKind);
        }

        Assert.Empty(await BlogAsync(_borisBlog));

        await OkAsync(await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", _boris));

        var shown = await PostAsync(post, null);
        Assert.Equal("boris", shown.GetProperty("coAuthor").GetProperty("nickname").GetString());
        Assert.Equal(_boris, shown.GetProperty("coAuthorAccountId").GetGuid());
        Assert.Equal(_author, shown.GetProperty("authorAccountId").GetGuid());
        Assert.Equal(JsonValueKind.Null, (await PostAsync(post, _author)).GetProperty("coAuthorInvitation").ValueKind);
    }

    [Fact]
    public async Task ThePostIsInBothBlogsAndOnceInTheSharedFeed()
    {
        var first = await PublishedAsync(blog: _borisBlog, author: _boris);
        var post = await CoAuthoredAsync();
        var last = await PublishedAsync(blog: _borisBlog, author: _boris);

        Assert.Equal([post], await BlogAsync(_authorBlog));
        Assert.Equal([last, post, first], await BlogAsync(_borisBlog));
        Assert.Single(await FeedAsync("/api/v1/feeds/fresh?limit=50", null), post);

        // Page by page, each once and in the same order.
        var pages = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await OkAsync(await SendAsync(
                HttpMethod.Get, $"/api/v1/feeds/blogs/{_borisBlog}?limit=1{(cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")}", null));
            pages.AddRange(IdsOf(page));
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        Assert.Equal([last, post, first], pages);
    }

    [Fact]
    public async Task APostPinnedInTheAuthorsBlogIsInItsPlaceInTheCoAuthors()
    {
        var post = await CoAuthoredAsync();
        await OkAsync(await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}/pin", _author));
        var later = await PublishedAsync(blog: _borisBlog, author: _boris);

        Assert.Equal([later, post], await BlogAsync(_borisBlog));
        var page = await OkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/feeds/blogs/{_borisBlog}", null));
        Assert.All(page.GetProperty("items").EnumerateArray(), i => Assert.False(i.GetProperty("pinned").GetBoolean()));
    }

    [Fact]
    public async Task TheSubscribersOfTheCoAuthorHaveThePostInTheirFeed()
    {
        using var subscribed = await SendAsync(HttpMethod.Put, $"/api/v1/blogs/{_borisBlog}/subscription", _vera);
        Assert.True(subscribed.IsSuccessStatusCode);
        var post = await CoAuthoredAsync();

        Assert.Equal([post], await FeedAsync("/api/v1/feeds/my", _vera));
    }

    [Fact]
    public async Task TheCoAuthorEditsTheTitleAndTheTextAndNothingElse()
    {
        var post = await CoAuthoredAsync();

        var edited = await OkAsync(await EditAsync(post, _boris, 2, new
        {
            title = "Новый заголовок",
            blogId = _borisBlog,
            comments = "nobody",
            noIndex = true,
        }));

        Assert.Equal("Новый заголовок", edited.GetProperty("title").GetString());
        Assert.Equal(_authorBlog, edited.GetProperty("blogId").GetGuid());
        Assert.Equal("everyone", edited.GetProperty("comments").GetString());
        Assert.False(edited.GetProperty("noIndex").GetBoolean());

        // The author sees in the history who made the version; the history stays the author's.
        var history = await OkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/versions", _author));
        var versions = history.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([true, false], versions.Select(v => v.GetProperty("byCoAuthor").GetBoolean()));
        Assert.Equal("boris", versions[0].GetProperty("coAuthor").GetProperty("nickname").GetString());

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, "/versions"),
            (HttpMethod.Post, "/unpublish"),
            (HttpMethod.Delete, ""),
            (HttpMethod.Put, "/pin"),
        })
        {
            using var refused = await SendAsync(method, $"/api/v1/posts/{post}{path}", _boris);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using var invites = await InviteAsync(post, "vera", _boris);
        Assert.Equal(HttpStatusCode.Forbidden, invites.StatusCode);
        using var stranger = await EditAsync(post, _vera, 3, new { title = "Чужая правка" });
        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
    }

    [Fact]
    public async Task NeitherOfTheTwoOverwritesTheOther()
    {
        var post = await CoAuthoredAsync();
        await OkAsync(await EditAsync(post, _boris, 2, new { title = "Правка соавтора" }));

        using var stale = await EditAsync(post, _author, 2, new { title = "Правка автора" });
        using var blind = await EditAsync(post, _author, null, new { title = "Правка автора" });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, blind.StatusCode);
        Assert.Equal("Правка соавтора", (await PostAsync(post, null)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task EachKeepsTheFilesOfTheOtherAndNeitherAddsAStrangers()
    {
        var authors = await UploadAsync(_author);
        var boriss = await UploadAsync(_boris);
        var unused = await UploadAsync(_author);
        var stranger = await UploadAsync(_vera);
        var post = await CoAuthoredAsync(authors);

        await OkAsync(await EditAsync(post, _boris, 2, new { title = "Две картинки" }, authors, boriss));
        await OkAsync(await EditAsync(post, _author, 3, new { title = "Без первой" }, boriss));
        // A picture taken out a version ago comes back: it was in the post.
        await OkAsync(await EditAsync(post, _boris, 4, new { title = "Снова две" }, authors, boriss));

        // The author's other uploads are no more the co-author's than a stranger's are.
        foreach (var foreign in new[] { stranger, unused })
        {
            using var refused = await EditAsync(post, _boris, 5, new { title = "Чужая" }, foreign);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.True(problem.GetProperty("errors").TryGetProperty("body.blocks[1].data.media", out _));
        }

        // The co-author leaves: their picture stays in the author's post and does not stop the author's edits.
        using var left = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/co-author", _boris);
        Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
        await OkAsync(await EditAsync(post, _author, 5, new { title = "Один" }, authors, boriss));
    }

    [Fact]
    public async Task DecliningWithdrawingAndLeavingEndIt()
    {
        var post = await PublishedAsync();
        await OkAsync(await InviteAsync(post, "boris"));

        using var stranger = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/co-author", _vera);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        using var declined = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/co-author", _boris);
        Assert.Equal(HttpStatusCode.NoContent, declined.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await PostAsync(post, _author)).GetProperty("coAuthorInvitation").ValueKind);

        await OkAsync(await InviteAsync(post, "boris"));
        using var withdrawn = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/co-author", _author);
        Assert.Equal(HttpStatusCode.NoContent, withdrawn.StatusCode);
        using var late = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", _boris);
        await ProblemAsync(late, HttpStatusCode.NotFound, CoAuthorEndpoints.InvitationNotFoundCode);

        foreach (var who in new[] { _boris, _author })
        {
            await OkAsync(await InviteAsync(post, "boris"));
            await OkAsync(await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", _boris));
            Assert.Equal([post], await BlogAsync(_borisBlog));
            using var ended = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/co-author", who);
            Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
            Assert.Equal(JsonValueKind.Null, (await PostAsync(post, null)).GetProperty("coAuthor").ValueKind);
            Assert.Empty(await BlogAsync(_borisBlog));
            using var edit = await EditAsync(post, _boris, 2, new { title = "Уже не соавтор" });
            Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);
        }
    }

    [Fact]
    public async Task OnePersonAtATimeIsInvited()
    {
        var post = await PublishedAsync();
        await OkAsync(await InviteAsync(post, "boris"));
        await OkAsync(await InviteAsync(post, "boris"));

        await ProblemAsync(await InviteAsync(post, "vera"), HttpStatusCode.Conflict, CoAuthorEndpoints.TakenCode);
        using var notInvited = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", _vera);
        await ProblemAsync(notInvited, HttpStatusCode.NotFound, CoAuthorEndpoints.InvitationNotFoundCode);

        await OkAsync(await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", _boris));
        await ProblemAsync(await InviteAsync(post, "vera"), HttpStatusCode.Conflict, CoAuthorEndpoints.TakenCode);
    }

    [Fact]
    public async Task OnlyTheAuthorInvitesAndOnlyARealOtherPerson()
    {
        var post = await PublishedAsync();
        var (frozen, frozenBlog) = await PersonAsync("frozen");
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
            (await db.Subsites.SingleAsync(s => s.Id == frozenBlog, Ct)).Freeze(api.Time.GetUtcNow());
            await db.SaveChangesAsync(Ct);
        }

        Assert.NotEqual(Guid.Empty, frozen);
        foreach (var nickname in new[] { "nobody-here", "", "anna", "frozen" })
        {
            using var invalid = await InviteAsync(post, nickname);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.True(problem.GetProperty("errors").TryGetProperty("nickname", out _));
        }

        await ProblemAsync(await InviteAsync(post, "boris", _vera), HttpStatusCode.Forbidden, PostEndpoints.NotAuthorCode);
        using var guest = await InviteAsync(post, "boris", Guid.Empty);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);

        // The invited person accepts with a confirmed email, as they would publish.
        var (gleb, _) = await PersonAsync("gleb", confirmed: false);
        await OkAsync(await InviteAsync(post, "gleb"));
        using var unconfirmed = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", gleb);
        await ProblemAsync(unconfirmed, HttpStatusCode.Forbidden, AccountPolicies.EmailNotConfirmedCode);
    }

    [Fact]
    public async Task ABlockBetweenTheTwoStopsTheInvitationAndItsAcceptance()
    {
        var post = await PublishedAsync();
        await BlockAsync(_boris, _author);
        await ProblemAsync(await InviteAsync(post, "boris"), HttpStatusCode.Forbidden, CoAuthorEndpoints.UnavailableCode);

        await OkAsync(await InviteAsync(post, "vera"));
        await BlockAsync(_author, _vera);
        using var accept = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", _vera);
        await ProblemAsync(accept, HttpStatusCode.Forbidden, CoAuthorEndpoints.UnavailableCode);
    }

    [Fact]
    public async Task AReaderWhoBlockedTheCoAuthorHasThePostInNoFeed()
    {
        var post = await CoAuthoredAsync();
        await BlockAsync(_vera, _boris);

        Assert.DoesNotContain(post, await FeedAsync("/api/v1/feeds/fresh?limit=50", _vera));
        Assert.Empty(await FeedAsync($"/api/v1/feeds/blogs/{_authorBlog}", _vera));
        Assert.Equal([post], await BlogAsync(_authorBlog));
    }

    [Fact]
    public async Task ADraftIsSharedWithNoOneAndTakingThePostOffTakesItFromTheCoAuthor()
    {
        var draft = Post.CreateDraft(_author, _authorBlog, "Черновик", PostFactory.Body("Текст."), api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(draft);
        await ProblemAsync(await InviteAsync(draft.Id, "boris"), HttpStatusCode.Conflict, PostEndpoints.NotPublishedCode);
        // Someone else's draft is not there at all.
        await ProblemAsync(await InviteAsync(draft.Id, "vera", _boris), HttpStatusCode.NotFound, PostEndpoints.PostNotFoundCode);

        var post = await CoAuthoredAsync();
        await OkAsync(await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/unpublish", _author));

        Assert.Empty(await BlogAsync(_borisBlog));
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}", _boris);
        Assert.Equal(HttpStatusCode.Gone, read.StatusCode);
        using var edit = await EditAsync(post, _boris, 3, new { title = "Правка" });
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);

        // Published again, it is as it was.
        await OkAsync(await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/publish", _author));
        Assert.Equal([post], await BlogAsync(_borisBlog));
    }

    [Theory]
    [InlineData(ModerationMarks.AntispamHold)]
    [InlineData(SanctionKinds.FeedExclusion)]
    [InlineData(SanctionKinds.LegalBlock)]
    public async Task WhatModerationKeepsOutOfTheFeedsIsOutOfBothBlogs(string kind)
    {
        var post = await CoAuthoredAsync();

        await ModerationMarks.PutAsync(api.Services, kind, post, api.Time.GetUtcNow(), Ct);

        Assert.Empty(await BlogAsync(_authorBlog));
        Assert.Empty(await BlogAsync(_borisBlog));
    }

    [Fact]
    public async Task APostBlockedByLawOrHeldTakesNoInvitationAndNoEditOfTheCoAuthor()
    {
        var held = await PublishedAsync();
        await ModerationMarks.PutAsync(api.Services, ModerationMarks.AntispamHold, held, api.Time.GetUtcNow(), Ct);
        await ProblemAsync(await InviteAsync(held, "boris"), HttpStatusCode.Conflict, CoAuthorEndpoints.UnderReviewCode);

        var post = await CoAuthoredAsync();
        await ModerationMarks.PutAsync(api.Services, SanctionKinds.LegalBlock, post, api.Time.GetUtcNow(), Ct);
        using var edit = await EditAsync(post, _boris, 2, new { title = "Правка" });
        Assert.Equal(HttpStatusCode.UnavailableForLegalReasons, edit.StatusCode);

        // Leaving stays possible.
        using var left = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/co-author", _boris);
        Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
    }

    [Fact]
    public async Task TheCoAuthorDoesNotRepostThePostTheyWrote()
    {
        var post = await CoAuthoredAsync();

        using var repost = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/reposts", _boris, new { });

        await ProblemAsync(repost, HttpStatusCode.Forbidden, RepostEndpoints.OwnPostCode);
    }

    private async Task<(Guid Account, Guid Blog)> PersonAsync(string nickname, bool confirmed = true)
    {
        api.Time.Advance(TimeSpan.FromSeconds(1));
        var now = api.Time.GetUtcNow();
        var account = Guid.CreateVersion7(now);
        if (confirmed)
        {
            var identity = new Account { Id = account, CreatedAt = now };
            identity.ConfirmEmail($"{nickname}@example.com", $"{nickname}@example.com", now);
            await api.SaveAsync<IdentityDbContext>(identity);
        }

        var blog = Subsite.CreatePersonal(account, now);
        blog.SetNickname(nickname);
        await api.SaveAsync<BlogsDbContext>(blog);
        return (account, blog.Id);
    }

    private async Task<Guid> PublishedAsync(Guid? image = null, Guid? blog = null, Guid? author = null)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var now = api.Time.GetUtcNow();
        var body = JsonSerializer.Serialize(Document(image is { } id ? [id] : []));
        var post = Post.CreateDraft(author ?? _author, blog ?? _authorBlog, "Заголовок", body, now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        return post.Id;
    }

    private async Task<Guid> CoAuthoredAsync(Guid? image = null)
    {
        var post = await PublishedAsync(image);
        await OkAsync(await InviteAsync(post, "boris"));
        await OkAsync(await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/co-author/accept", _boris));
        return post;
    }

    private static object Document(params Guid[] images) => new
    {
        version = 1,
        blocks = new object[] { new { id = "p1", type = "paragraph", data = new { text = "Текст." } } }
            .Concat(images.Select((media, i) => (object)new
            {
                id = $"i{i}",
                type = "image",
                data = new { media, caption = "", width = 10, height = 10 },
            })),
    };

    private Task<HttpResponseMessage> InviteAsync(Guid post, string nickname, Guid? by = null) =>
        SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}/co-author", by ?? _author, new { nickname });

    private async Task<HttpResponseMessage> EditAsync(Guid post, Guid by, int? revision, object fields, params Guid[] images)
    {
        var input = JsonSerializer.SerializeToNode(fields)!.AsObject();
        input["body"] = JsonSerializer.SerializeToNode(Document(images));
        input["expectedRevision"] = revision;
        return await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}", by, input);
    }

    private async Task BlockAsync(Guid owner, Guid account)
    {
        using var blocked = await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{account}", owner);
        Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);
    }

    private async Task<JsonElement> PostAsync(Guid post, Guid? reader) =>
        await OkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}", reader));

    private Task<List<Guid>> BlogAsync(Guid blog) => FeedAsync($"/api/v1/feeds/blogs/{blog}", null);

    private async Task<List<Guid>> FeedAsync(string path, Guid? reader) =>
        IdsOf(await OkAsync(await SendAsync(HttpMethod.Get, path, reader)));

    private static List<Guid> IdsOf(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

    private async Task<Guid> UploadAsync(Guid account)
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, .. "IHDR"u8, .. new byte[240]];
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media")
        {
            Content = new MultipartFormDataContent { { file, "file", "picture.png" } },
        };
        request.As(account.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (account is { } id && id != Guid.Empty)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
            return JsonSerializer.Deserialize<JsonElement>(text);
        }
    }

    private static async Task ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        }
    }
}
