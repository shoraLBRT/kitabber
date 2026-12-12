using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Comments;
using Platform.Modules.Reactions;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>The Api host on PostgreSQL and Redis in Testcontainers, recording the SQL reads of the module contexts.</summary>
public sealed class HotReadApi : IntegrationApiFactory
{
    public HotReadApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services =>
        {
            services.ConfigureDbContext<PostsDbContext>(o => o.AddInterceptors(Reads));
            services.ConfigureDbContext<CommentsDbContext>(o => o.AddInterceptors(Reads));
            services.ConfigureDbContext<ReactionsDbContext>(o => o.AddInterceptors(Reads));
            services.ConfigureDbContext<BlogsDbContext>(o => o.AddInterceptors(Reads));
        });

    /// <summary>The reads the host's module contexts sent while <see cref="ReadRecorder.Recording"/> was on.</summary>
    public ReadRecorder Reads { get; } = new();
}

/// <summary>Records the text and the parameters of every SELECT a context sends, so a test can ask for its plan.</summary>
public sealed class ReadRecorder : DbCommandInterceptor
{
    private readonly ConcurrentQueue<(string Sql, NpgsqlParameter[] Parameters)> _reads = new();

    public bool Recording { get; set; }

    public IReadOnlyCollection<(string Sql, NpgsqlParameter[] Parameters)> Reads => _reads;

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        var sql = command.CommandText.TrimStart();
        if (Recording
            && (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            && !sql.Contains("outbox_", StringComparison.Ordinal))
        {
            _reads.Enqueue((sql, [.. command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone())]));
        }

        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}

/// <summary>
/// E17-04 (spec section 6, ADR-0262): the reads behind the home page and a post page — the fresh, popular, top, blog and tag
/// feeds, the post, its comments and what to read after it — on a database of thousands of posts, comments and likes. No read scans a whole large
/// table (every one finds its rows by an index), and the fresh feed answers within the 200 ms of the spec at the 95th
/// percentile. A new read without its index fails here, not in production.
/// </summary>
public sealed class HotReadPlanApiTests(HotReadApi api) : IClassFixture<HotReadApi>, IAsyncLifetime
{
    // Enough rows for real statistics; the large tables are the ones whose whole scan the test refuses.
    private const int _postCount = 3000;
    private const int _blogCount = 30;
    private const int _commentCount = 3000;
    private const long _largeTable = 1000;

    private HttpClient _client = null!;
    private Guid _blog;
    private Guid _post;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        await SeedAsync();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task HotReadsFindTheirRowsByAnIndex()
    {
        api.Reads.Recording = true;
        try
        {
            foreach (var address in HotAddresses())
            {
                using var response = await _client.GetAsync(address, Ct);
                Assert.True(response.IsSuccessStatusCode, $"{address}: {(int)response.StatusCode}");
            }
        }
        finally
        {
            api.Reads.Recording = false;
        }

        Assert.NotEmpty(api.Reads.Reads);
        var large = await LargeTablesAsync();
        var scans = new List<string>();
        foreach (var (sql, parameters) in api.Reads.Reads)
        {
            foreach (var table in await SeqScansAsync(sql, parameters))
            {
                if (large.Contains(table))
                {
                    scans.Add($"{table}: {sql}");
                }
            }
        }

        Assert.True(scans.Count == 0, $"Reads that scan a whole large table:\n{string.Join("\n\n", scans)}");
    }

    [Fact]
    public async Task FreshFeedAnswersWithin200MillisecondsAtThe95thPercentile()
    {
        // The first call warms the host (JIT, connection pool), as a running server is.
        (await _client.GetAsync("/api/v1/feeds/fresh?limit=20", Ct)).Dispose();
        var times = new List<double>();
        for (var i = 0; i < 40; i++)
        {
            var watch = Stopwatch.StartNew();
            using var response = await _client.GetAsync("/api/v1/feeds/fresh?limit=20", Ct);
            watch.Stop();
            Assert.True(response.IsSuccessStatusCode);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        var p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
        Assert.True(p95 <= 200, $"p95 of the fresh feed is {p95:F0} ms.");
    }

    private IEnumerable<string> HotAddresses() =>
    [
        "/api/v1/feeds/fresh?limit=20",
        "/api/v1/feeds/popular?limit=20",
        $"/api/v1/feeds/blogs/{_blog}?limit=20",
        "/api/v1/feeds/tags/книги?limit=20",
        $"/api/v1/posts/{_post}",
        $"/api/v1/posts/{_post}/comments",
        $"/api/v1/posts/{_post}/recommendations",
        "/api/v1/feeds/top/month?limit=20",
    ];

    private async Task SeedAsync()
    {
        var start = api.Time.GetUtcNow().AddDays(-30);
        var blogs = Enumerable.Range(0, _blogCount)
            .Select(i => Subsite.CreatePersonal(Guid.CreateVersion7(start.AddSeconds(i)), start))
            .ToArray();
        await api.SaveAsync<BlogsDbContext>(blogs);
        _blog = blogs[0].Id;

        var posts = new List<object>(_postCount);
        for (var i = 0; i < _postCount; i++)
        {
            var blog = blogs[i % _blogCount];
            var at = start.AddMinutes(i * 10);
            var text = i % 10 == 0 ? $"Пост {i}. #Книги" : $"Пост {i}.";
            var post = Post.CreateDraft(blog.OwnerAccountId!.Value, blog.Id, $"Пост {i}", PostFactory.Body(text), at);
            post.Publish(at);
            posts.Add(post);
        }

        await api.SaveAsync<PostsDbContext>([.. posts]);
        _post = ((Post)posts[^1]).Id;

        var commenter = blogs[1].OwnerAccountId!.Value;
        var comments = new List<object>(_commentCount);
        for (var i = 0; i < _commentCount; i++)
        {
            // A long discussion under the newest post, the rest spread over the others.
            var post = i % 3 == 0 ? _post : ((Post)posts[i % _postCount]).Id;
            comments.Add(Comment.CreateNative(commenter, post, parent: null, $"Комментарий {i}", start.AddMinutes(i)));
        }

        await api.SaveAsync<CommentsDbContext>([.. comments]);

        // A like on every post from a reader of its own, so the reactions are a large table too.
        var likes = posts.Cast<Post>()
            .Select((post, i) => (object)Reaction.Like(
                ReactionTarget.Post, post.Id, post.Id, Guid.CreateVersion7(start.AddSeconds(i)), start.AddMinutes(i)))
            .ToArray();
        await api.SaveAsync<ReactionsDbContext>(likes);

        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var analyze = new NpgsqlCommand("ANALYZE", connection);
        await analyze.ExecuteNonQueryAsync(Ct);
    }

    // Tables, as schema.table, with at least _largeTable rows after ANALYZE.
    private async Task<HashSet<string>> LargeTablesAsync()
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
            "WHERE c.relkind = 'r' AND c.reltuples >= @rows",
            connection);
        command.Parameters.AddWithValue("rows", (float)_largeTable);
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            tables.Add(reader.GetString(0));
        }

        Assert.Contains("posts.posts", tables);
        Assert.Contains("comments.comments", tables);
        return tables;
    }

    // The tables a read scans whole, by its plan for these very parameters. With sequential scans priced out the planner
    // takes any index that serves the read, whatever the size of the test data: a Seq Scan left in the plan means that
    // no index can serve it.
    private async Task<IEnumerable<string>> SeqScansAsync(string sql, NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off", connection))
        {
            await off.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand($"EXPLAIN (FORMAT JSON, VERBOSE) {sql}", connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(parameter.Clone());
        }
        var plan = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Ct))!);
        var tables = new List<string>();
        Walk(plan.RootElement[0].GetProperty("Plan"), tables);
        return tables;
    }

    private static void Walk(JsonElement node, List<string> tables)
    {
        if (node.GetProperty("Node Type").GetString() == "Seq Scan")
        {
            tables.Add($"{node.GetProperty("Schema").GetString()}.{node.GetProperty("Relation Name").GetString()}");
        }

        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                Walk(child, tables);
            }
        }
    }
}
