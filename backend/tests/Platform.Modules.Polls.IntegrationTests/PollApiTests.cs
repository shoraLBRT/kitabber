using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Polls.IntegrationTests;

/// <summary>The API host with the real Posts, Blogs and Polls modules and the test sign-in.</summary>
public sealed class PollsApi : IntegrationApiFactory
{
    public PollsApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services => services.AddTestAuthentication());
}

/// <summary>
/// E05-16 (FR-EDITOR, ADR-0146): a poll block of a post gets the server's ids on saving; one account has one vote,
/// checked by the server, and a new vote replaces the old one; the counts come after voting (and to the author); the
/// list of voters is closed in an anonymous poll to everyone, the author included; a voted poll is not changed.
/// </summary>
public sealed class PollApiTests(PollsApi api) : IClassFixture<PollsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _reader;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "author@example.test");
        _reader = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(2));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SavingAPostGivesThePollTheServersIdsWhateverTheClientSent()
    {
        var forged = Guid.CreateVersion7();

        var post = await CreateAsync(Body(poll: forged.ToString("D"), optionIds: [forged.ToString("D"), string.Empty]));

        var data = Poll(post);
        var pollId = data.GetProperty("poll").GetGuid();
        Assert.NotEqual(forged, pollId);
        var options = OptionIds(data);
        Assert.Equal(2, options.Count);
        Assert.DoesNotContain(forged, options);
        Assert.Equal(2, options.Distinct().Count());
    }

    [Fact]
    public async Task AGuestSeesThePollWithoutCountsAndCannotVote()
    {
        var (poll, options) = await PublishedPollAsync();

        var view = await GetAsync(poll, null);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("results").ValueKind);
        Assert.Equal(0, view.GetProperty("mine").GetArrayLength());

        using var vote = await VoteAsync(poll, null, options[0]);
        Assert.Equal(HttpStatusCode.Unauthorized, vote.StatusCode);
    }

    [Fact]
    public async Task TheResultsComeAfterVotingAndToTheAuthor()
    {
        var (poll, options) = await PublishedPollAsync();

        Assert.Equal(JsonValueKind.Null, (await GetAsync(poll, _reader)).GetProperty("results").ValueKind);
        var author = await GetAsync(poll, _author);
        Assert.Equal(0, author.GetProperty("results").GetProperty("voters").GetInt32());

        using var vote = await VoteAsync(poll, _reader, options[1]);

        Assert.Equal(HttpStatusCode.OK, vote.StatusCode);
        var view = await vote.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal([options[1]], view.GetProperty("mine").EnumerateArray().Select(e => e.GetGuid()));
        var results = view.GetProperty("results");
        Assert.Equal(1, results.GetProperty("voters").GetInt32());
        Assert.Equal([0, 1], results.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("votes").GetInt32()));
        Assert.Equal([0, 100], results.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("percent").GetInt32()));
    }

    [Fact]
    public async Task OneAccountHasOneVoteAndANewVoteReplacesIt()
    {
        var (poll, options) = await PublishedPollAsync();

        using (var first = await VoteAsync(poll, _reader, options[0]))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var again = await VoteAsync(poll, _reader, options[0]))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        }

        using var changed = await VoteAsync(poll, _reader, options[1]);

        var results = (await changed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("results");
        Assert.Equal(1, results.GetProperty("voters").GetInt32());
        Assert.Equal([0, 1], results.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("votes").GetInt32()));
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PollsDbContext>();
        Assert.Equal(1, await db.Ballots.CountAsync(b => b.PollId == poll, Ct));
        Assert.Equal(1, await db.BallotChoices.CountAsync(c => c.PollId == poll, Ct));
    }

    [Fact]
    public async Task TheDatabaseRefusesASecondBallotOfTheSameAccount()
    {
        var (poll, _) = await PublishedPollAsync();
        var now = api.Time.GetUtcNow();
        await api.SaveAsync<PollsDbContext>(new Ballot { PollId = poll, AccountId = _reader, VotedAt = now });

        await Assert.ThrowsAsync<DbUpdateException>(
            () => api.SaveAsync<PollsDbContext>(new Ballot { PollId = poll, AccountId = _reader, VotedAt = now }));
    }

    [Fact]
    public async Task AVoteOutsideTheRulesOfThePollIsRefused()
    {
        var (poll, options) = await PublishedPollAsync();

        using var two = await VoteAsync(poll, _reader, options[0], options[1]);
        using var foreign = await VoteAsync(poll, _reader, Guid.CreateVersion7());
        using var none = await VoteAsync(poll, _reader);

        Assert.Equal(HttpStatusCode.BadRequest, two.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await GetAsync(poll, _reader)).GetProperty("results").ValueKind);
    }

    [Fact]
    public async Task AMultipleChoicePollTakesSeveralOptions()
    {
        var (poll, options) = await PublishedPollAsync(multiple: true);

        using var vote = await VoteAsync(poll, _reader, options[0], options[1]);

        Assert.Equal(HttpStatusCode.OK, vote.StatusCode);
        var results = (await vote.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("results");
        Assert.Equal(1, results.GetProperty("voters").GetInt32());
        Assert.Equal([100, 100], results.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("percent").GetInt32()));
    }

    [Fact]
    public async Task ATakenBackVoteHidesTheCountsAgain()
    {
        var (poll, options) = await PublishedPollAsync();
        using (await VoteAsync(poll, _reader, options[0]))
        {
        }

        using var retract = await SendAsync(HttpMethod.Delete, $"/api/v1/polls/{poll}/vote", null, _reader);

        Assert.Equal(HttpStatusCode.OK, retract.StatusCode);
        var view = await retract.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("results").ValueKind);
        Assert.Equal(0, view.GetProperty("mine").GetArrayLength());
        Assert.Equal(0, (await GetAsync(poll, _author)).GetProperty("results").GetProperty("voters").GetInt32());
    }

    [Fact]
    public async Task AnAnonymousPollNamesNoVoterToAnyoneTheAuthorIncluded()
    {
        var (poll, options) = await PublishedPollAsync(anonymous: true);
        using (await VoteAsync(poll, _author, options[0]))
        {
        }

        using var author = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}/voters?option={options[0]}", null, _author);
        using var guest = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}/voters?option={options[0]}", null, null);

        Assert.Equal(HttpStatusCode.Forbidden, author.StatusCode);
        Assert.Contains(PollEndpoints.AnonymousCode, await author.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        // The counts stay open to the voters.
        Assert.Equal(1, (await GetAsync(poll, _author)).GetProperty("results").GetProperty("voters").GetInt32());
    }

    [Fact]
    public async Task AnOpenPollListsTheVotersOfAnOptionToThoseWhoSeeTheCounts()
    {
        var (poll, options) = await PublishedPollAsync();
        using (await VoteAsync(poll, _author, options[1]))
        {
        }

        using var notVoted = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}/voters?option={options[1]}", null, _reader);
        using var list = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}/voters?option={options[1]}", null, _author);
        using var other = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}/voters?option={options[0]}", null, _author);
        using var unknown = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}/voters?option={Guid.CreateVersion7()}", null, _author);

        Assert.Equal(HttpStatusCode.Forbidden, notVoted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var items = (await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(0, (await other.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task APollOfADraftTakesNoVotes()
    {
        var post = await CreateAsync(Body());
        var data = Poll(post);

        using var vote = await VoteAsync(data.GetProperty("poll").GetGuid(), _reader, OptionIds(data)[0]);

        Assert.Equal(HttpStatusCode.NotFound, vote.StatusCode);
    }

    [Fact]
    public async Task APollWithVotesIsNotChangedButMayBeSavedAsItIsOrRemoved()
    {
        var post = await CreateAsync(Body());
        var postId = post.GetProperty("id").GetGuid();
        await PublishAsync(postId);
        var data = Poll(post);
        var poll = data.GetProperty("poll").GetGuid();
        var options = OptionIds(data);
        using (await VoteAsync(poll, _reader, options[0]))
        {
        }

        var ids = options.Select(o => o.ToString("D")).ToArray();
        using var changed = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{postId}", Body(poll.ToString("D"), ids, second: "Какао"), _author);
        Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
        Assert.Contains("body.blocks[0].data", await changed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        using var same = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{postId}", Body(poll.ToString("D"), ids), _author);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        var kept = Poll(await same.Content.ReadFromJsonAsync<JsonElement>(Ct));
        Assert.Equal(poll, kept.GetProperty("poll").GetGuid());
        Assert.Equal(options, OptionIds(kept));
        Assert.Equal(1, (await GetAsync(poll, _reader)).GetProperty("results").GetProperty("voters").GetInt32());

        using var removed = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{postId}", TextOnly(), _author);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        using var gone = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}", null, _reader);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task BringingAVersionBackKeepsAVotedPollAsItIsNow()
    {
        // E07-09 (ADR-0156): the first version had the poll with «Кофе»; it was changed to «Какао» before anyone
        // voted; a rollback to the first version brings the text back, not the options of the voted poll.
        var post = await CreateAsync(Body());
        var postId = post.GetProperty("id").GetGuid();
        await PublishAsync(postId);
        var poll = Poll(post).GetProperty("poll").GetString()!;
        var options = OptionIds(Poll(post)).Select(o => o.ToString("D")).ToArray();
        JsonElement now;
        using (var edited = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{postId}", Body(poll, options, second: "Какао"), _author))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            now = Poll(await edited.Content.ReadFromJsonAsync<JsonElement>(Ct));
        }

        using (await VoteAsync(Guid.Parse(poll), _reader, OptionIds(now)[0]))
        {
        }

        using var restored = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{postId}/versions/1/restore", "{}", _author);

        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var kept = Poll(await restored.Content.ReadFromJsonAsync<JsonElement>(Ct));
        Assert.Equal(poll, kept.GetProperty("poll").GetString());
        Assert.Equal("Какао", kept.GetProperty("options")[1].GetProperty("text").GetString());
        Assert.Equal(1, (await GetAsync(Guid.Parse(poll), _reader)).GetProperty("results").GetProperty("voters").GetInt32());
    }

    [Fact]
    public async Task APollWithoutVotesIsEditedAndKeepsTheIdsOfTheOptionsItKeeps()
    {
        var post = await CreateAsync(Body());
        var postId = post.GetProperty("id").GetGuid();
        var data = Poll(post);
        var poll = data.GetProperty("poll").GetString()!;
        var options = OptionIds(data);

        using var edited = await SendAsync(
            HttpMethod.Put, $"/api/v1/posts/{postId}", Body(poll, [options[0].ToString("D"), string.Empty], second: "Какао"), _author);

        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var after = Poll(await edited.Content.ReadFromJsonAsync<JsonElement>(Ct));
        Assert.Equal(poll, after.GetProperty("poll").GetString());
        Assert.Equal(options[0], OptionIds(after)[0]);
        Assert.NotEqual(options[1], OptionIds(after)[1]);
    }

    [Fact]
    public async Task APollOfAnotherPostCannotBeTakenOver()
    {
        var (poll, options) = await PublishedPollAsync();

        var other = await CreateAsync(Body(poll.ToString("D"), [.. options.Select(o => o.ToString("D"))]));

        var data = Poll(other);
        Assert.NotEqual(poll, data.GetProperty("poll").GetGuid());
        Assert.DoesNotContain(options[0], OptionIds(data));
    }

    private async Task<(Guid Poll, IReadOnlyList<Guid> Options)> PublishedPollAsync(bool anonymous = false, bool multiple = false)
    {
        var post = await CreateAsync(Body(anonymous: anonymous, multiple: multiple));
        await PublishAsync(post.GetProperty("id").GetGuid());
        var data = Poll(post);
        return (data.GetProperty("poll").GetGuid(), OptionIds(data));
    }

    private static JsonElement Poll(JsonElement post) => post.GetProperty("body").GetProperty("blocks")[0].GetProperty("data");

    private static List<Guid> OptionIds(JsonElement data) =>
        [.. data.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("id").GetGuid())];

    private static string Body(
        string poll = "", string[]? optionIds = null, string second = "Кофе", bool anonymous = false, bool multiple = false)
    {
        var ids = optionIds ?? [string.Empty, string.Empty];
        var data = new
        {
            poll,
            question = "Чай или кофе?",
            options = new object[] { new { id = ids[0], text = "Чай" }, new { id = ids[1], text = second } },
            anonymous,
            multiple,
        };
        return JsonSerializer.Serialize(new
        {
            title = "Пост с опросом",
            body = new { version = 1, blocks = new object[] { new { id = "p1", type = "poll", data } } },
        });
    }

    private static string TextOnly() => JsonSerializer.Serialize(new
    {
        title = "Пост без опроса",
        body = new { version = 1, blocks = new object[] { new { id = "t1", type = "paragraph", data = new { text = "Текст" } } } },
    });

    private async Task<JsonElement> CreateAsync(string body)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", body, _author);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task PublishAsync(Guid postId)
    {
        using var response = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{postId}/publish", null, _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<JsonElement> GetAsync(Guid poll, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/polls/{poll}", null, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private Task<HttpResponseMessage> VoteAsync(Guid poll, Guid? account, params Guid[] options) =>
        SendAsync(HttpMethod.Put, $"/api/v1/polls/{poll}/vote", JsonSerializer.Serialize(new { options }), account);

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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? content, Guid? account)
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
