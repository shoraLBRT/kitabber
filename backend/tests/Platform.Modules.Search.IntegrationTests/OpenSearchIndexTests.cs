using Platform.Testing.Containers;

namespace Platform.Modules.Search.IntegrationTests;

/// <summary>
/// E14-01, ADR-0094: <see cref="OpenSearchIndex"/> on the OpenSearch of compose.yaml — Russian morphology, removal and
/// the full replacement of an index behind its alias. Every test has indexes of its own (a prefix).
/// </summary>
public sealed class OpenSearchIndexTests(OpenSearchFixture openSearch)
{
    private static readonly DateTimeOffset _at = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PostIsFoundByAnotherFormOfItsWordsAndLeavesWhenRemoved()
    {
        using var index = NewIndex();
        var post = Post("Как воспитывать котов", "Коты любят спать на подоконниках.");
        var other = Post("Про собак", "Собаки гуляют.");

        await index.PutAsync(post, Ct);
        await index.PutAsync(other, Ct);

        await WaitForAsync(index, SearchIndexKind.Posts, "кот", [post.Id]);
        await WaitForAsync(index, SearchIndexKind.Posts, "коты на подоконнике", [post.Id]);
        await index.RemoveAsync(SearchIndexKind.Posts, post.Id, Ct);
        await WaitForAsync(index, SearchIndexKind.Posts, "кот", []);
        // Removing what is not there is not an error.
        await index.RemoveAsync(SearchIndexKind.Posts, post.Id, Ct);
    }

    [Fact]
    public async Task FindTakesTheFiltersOfTheResultsPage()
    {
        // E14-03, ADR-0124: the titles only, the period, the black list and the order by date, page by page.
        using var index = NewIndex();
        var blockedAuthor = Guid.NewGuid();
        var old = Post("Коты зимой", "Текст", _at.AddDays(-30));
        var fresh = Post("Зима", "Коты спят у батареи.", _at.AddHours(-2));
        var blocked = new IndexedPost(Guid.NewGuid(), Guid.NewGuid(), blockedAuthor, "Кот Бориса", "Текст", _at.AddHours(-1));
        var blockedBlog = new IndexedBlog(Guid.NewGuid(), IndexedBlog.PersonalKind, blockedAuthor, "Коты", null, null);
        var topic = new IndexedBlog(Guid.NewGuid(), IndexedBlog.TopicKind, blockedAuthor, "Коты", null, null);
        foreach (var document in new IndexedDocument[] { old, fresh, blocked, blockedBlog, topic })
        {
            await index.PutAsync(document, Ct);
        }

        await WaitForAsync(index, SearchIndexKind.Posts, "кот", [old.Id, fresh.Id, blocked.Id]);
        await WaitForAsync(index, SearchIndexKind.Blogs, "кот", [blockedBlog.Id, topic.Id]);

        async Task<IEnumerable<Guid>> FindAsync(SearchIndexKind kind, SearchQuery query) =>
            (await index.FindAsync(kind, query, Ct)).Select(d => d.Id);

        Assert.Equal([blocked.Id, fresh.Id, old.Id], await FindAsync(SearchIndexKind.Posts, new("кот", 0, 10, SearchOrder.Date)));
        Assert.Equal([fresh.Id], await FindAsync(SearchIndexKind.Posts, new("кот", 1, 1, SearchOrder.Date)));
        Assert.Equal(
            new[] { old.Id, blocked.Id }.Order(),
            (await FindAsync(SearchIndexKind.Posts, new("кот", 0, 10, TitlesOnly: true))).Order());
        Assert.Equal(
            new[] { fresh.Id, blocked.Id }.Order(),
            (await FindAsync(SearchIndexKind.Posts, new("кот", 0, 10, PublishedSince: _at.AddDays(-7)))).Order());
        Assert.Equal(
            new[] { old.Id, fresh.Id }.Order(),
            (await FindAsync(SearchIndexKind.Posts, new("кот", 0, 10, ExcludedAccounts: [blockedAuthor]))).Order());
        Assert.Equal(
            [topic.Id],
            await FindAsync(SearchIndexKind.Blogs, new("кот", 0, 10, ExcludedAccounts: [blockedAuthor])));
        Assert.Equal(
            [blockedBlog.Id],
            await FindAsync(SearchIndexKind.Blogs, new("кот", 0, 10, BlogKind: IndexedBlog.PersonalKind)));
    }

    [Fact]
    public async Task IndexCreatedBeforeTheOriginTakesTelegramPostsAndFiltersByOrigin()
    {
        // ADR-0244: the index of posts as it was before E19-12 — strict, without «origin».
        using var index = NewIndex();
        using (var http = new HttpClient { BaseAddress = openSearch.Url })
        {
            var alias = index.Alias(SearchIndexKind.Posts);
            var old = new System.Text.Json.Nodes.JsonObject
            {
                ["mappings"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["dynamic"] = "strict",
                    ["properties"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["title"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "text" },
                        ["text"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "text" },
                        ["blogId"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "keyword" },
                        ["authorAccountId"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "keyword" },
                        ["publishedAt"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "date" },
                    },
                },
                ["aliases"] = new System.Text.Json.Nodes.JsonObject { [alias] = new System.Text.Json.Nodes.JsonObject() },
            };
            using var content = new StringContent(old.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            using var created = await http.PutAsync(new Uri($"{alias}_old", UriKind.Relative), content, Ct);
            created.EnsureSuccessStatusCode();
        }

        var native = Post("Сад весной", "Текст");
        var carried = Post("Сад из канала", "Текст") with { Origin = "telegram" };
        await index.PutAsync(native, Ct);
        await index.PutAsync(carried, Ct);
        await WaitForAsync(index, SearchIndexKind.Posts, "сад", [native.Id, carried.Id]);

        Assert.Equal([carried.Id], (await index.FindAsync(SearchIndexKind.Posts, new("сад", 0, 10, Origin: "telegram"), Ct)).Select(d => d.Id));
        Assert.Equal([native.Id], (await index.FindAsync(SearchIndexKind.Posts, new("сад", 0, 10, Origin: "native"), Ct)).Select(d => d.Id));
    }

    [Fact]
    public async Task BlogsAndTopicsAreFoundByNameNicknameAndDescription()
    {
        using var index = NewIndex();
        var blog = new IndexedBlog(Guid.CreateVersion7(_at), IndexedBlog.PersonalKind, Guid.NewGuid(), "Анна", "anna_cats",
            "Пишу о кошках");
        var topic = new IndexedBlog(Guid.CreateVersion7(_at), IndexedBlog.TopicKind, null, "Астрономия", "astro", null);

        await index.PutAsync(blog, Ct);
        await index.PutAsync(topic, Ct);

        await WaitForAsync(index, SearchIndexKind.Blogs, "кошка", [blog.Id]);
        await WaitForAsync(index, SearchIndexKind.Blogs, "anna_cats", [blog.Id]);
        await WaitForAsync(index, SearchIndexKind.Blogs, "астрономии", [topic.Id]);
    }

    [Fact]
    public async Task ReplacingAnIndexKeepsOnlyTheNewDocumentsAndCanBeRepeated()
    {
        using var index = NewIndex();
        var stale = Post("Старый пост", "Удалён давно");
        await index.PutAsync(stale, Ct);
        var fresh = Enumerable.Range(0, OpenSearchIndex.BulkSize + 3)
            .Select(i => Post($"Новый пост {i}", "Свежий текст"))
            .ToList();

        Assert.Equal(fresh.Count, await index.ReplaceAllAsync(SearchIndexKind.Posts, Async(fresh), Ct));
        Assert.Equal(fresh.Count, await index.ReplaceAllAsync(SearchIndexKind.Posts, Async(fresh), Ct));

        Assert.Empty(await index.SearchAsync(SearchIndexKind.Posts, "старый", 10, Ct));
        Assert.Equal(10, (await index.SearchAsync(SearchIndexKind.Posts, "свежий", 10, Ct)).Count);
        // Writes after the replacement go into the new index.
        var later = Post("Поздний пост", "Пришёл после");
        await index.PutAsync(later, Ct);
        await WaitForAsync(index, SearchIndexKind.Posts, "поздний", [later.Id]);
    }

    [Fact]
    public async Task SuggestionsFindTheStartOfTheLastWordWithTheDocument()
    {
        using var index = NewIndex();
        var post = Post("Как воспитывать котов", "Коты любят спать.");
        var topic = new IndexedBlog(Guid.CreateVersion7(_at), IndexedBlog.TopicKind, null, "Астрономия", "astro", null);
        await index.PutAsync(post, Ct);
        await index.PutAsync(topic, Ct);

        // Each index refreshes on its own schedule: wait for both, not only for the first one written.
        await WaitForSuggestionsAsync(index, SearchIndexKind.Posts, "воспитывать ко", [post]);
        await WaitForSuggestionsAsync(index, SearchIndexKind.Blogs, "астр", [topic]);
        Assert.Empty(await index.SuggestAsync(SearchIndexKind.Posts, "собаки ко", 5, Ct));
        using var empty = NewIndex();
        Assert.Empty(await empty.SuggestAsync(SearchIndexKind.Blogs, "астр", 5, Ct));
    }

    [Fact]
    public async Task SearchingAnIndexThatWasNeverWrittenFindsNothing()
    {
        using var index = NewIndex();

        Assert.Empty(await index.SearchAsync(SearchIndexKind.Blogs, "что-нибудь", 10, Ct));
    }

    private OpenSearchIndex NewIndex() =>
        new(new OpenSearchOptions(openSearch.Url, $"t{Guid.NewGuid():N}_"), TimeProvider.System);

    private static IndexedPost Post(string title, string text, DateTimeOffset? at = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), title, text, at ?? _at);

    private static async IAsyncEnumerable<IndexedDocument> Async(IEnumerable<IndexedDocument> documents)
    {
        foreach (var document in documents)
        {
            await Task.Yield();
            yield return document;
        }
    }

    // A write is suggested after the next refresh of the index (a second by default).
    private static async Task WaitForSuggestionsAsync(
        OpenSearchIndex index, SearchIndexKind kind, string query, IReadOnlyList<IndexedDocument> expected)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            var found = await index.SuggestAsync(kind, query, 10, Ct);
            if (found.SequenceEqual(expected))
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"«{query}» suggested [{string.Join(", ", found)}]");
            await Task.Delay(200, Ct);
        }
    }

    // A write is searchable after the next refresh of the index (a second by default).
    private static async Task WaitForAsync(
        OpenSearchIndex index, SearchIndexKind kind, string query, IReadOnlyList<Guid> expected)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            var found = await index.SearchAsync(kind, query, 10, Ct);
            if (found.Order().SequenceEqual(expected.Order()))
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"«{query}» found [{string.Join(", ", found)}]");
            await Task.Delay(200, Ct);
        }
    }
}
