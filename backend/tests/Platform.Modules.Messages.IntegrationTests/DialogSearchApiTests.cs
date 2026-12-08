using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity;
using Platform.Testing.Api;

namespace Platform.Modules.Messages.IntegrationTests;

/// <summary>
/// E13-07 (FR-MSG, ADR-0202) on a real database: <c>GET /dialogs?q=</c> finds the account's own dialogs by the name or the
/// nickname of the other person, wherever in the list they are, and nobody else's.
/// </summary>
public sealed class DialogSearchApiTests(MessagesApi api) : IClassFixture<MessagesApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _me;
    private Guid _boris;
    private Guid _vera;
    private Guid _percent;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _me = await PersonAsync(1, "Анна Я", "anna_me");
        _boris = await PersonAsync(2, "Борис Иванов", "boris_i");
        _vera = await PersonAsync(3, "Вера Иванова", "verochka");
        _percent = await PersonAsync(4, "100% Глеб", "glebxi");
        // The oldest dialog is with Boris: on a page of one he is the last.
        foreach (var peer in new[] { _boris, _vera, _percent })
        {
            await WriteAsync(_me, peer);
        }
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ADialogIsFoundByAPartOfTheNameOrTheNicknameInAnyCase()
    {
        Assert.Equal([_boris], await FoundAsync("бОРис"));
        Assert.Equal([_vera, _boris], await FoundAsync("  иванов "));
        Assert.Equal([_vera], await FoundAsync("ROCH"));
        Assert.Equal([_vera], await FoundAsync("@verochka"));
        Assert.Empty(await FoundAsync("Привет"));
        Assert.Equal([_percent, _vera, _boris], await FoundAsync(" "));
        Assert.Equal([_percent, _vera, _boris], await FoundAsync("@"));
    }

    [Fact]
    public async Task TheSignsOfAPatternMatchOnlyThemselves()
    {
        Assert.Equal([_percent], await FoundAsync("%"));
        // «_» is any letter in a pattern: «glebxi» must not answer to «b_i».
        Assert.Empty(await FoundAsync("b_i"));
        Assert.Equal([_boris], await FoundAsync("s_i"));
        Assert.Empty(await FoundAsync(@"\"));
    }

    [Fact]
    public async Task TheSearchGoesPastThePageAndIsItselfPagedWithTheSameRows()
    {
        var alone = await GetAsync("/api/v1/dialogs?limit=1&q=борис", _me);
        Assert.Equal([_boris], Peers(alone.Body));
        Assert.Equal(JsonValueKind.Null, alone.Body.GetProperty("nextCursor").ValueKind);

        var first = await GetAsync("/api/v1/dialogs?limit=1&q=иванов", _me);
        Assert.Equal([_vera], Peers(first.Body));
        var cursor = first.Body.GetProperty("nextCursor").GetString();
        var second = await GetAsync($"/api/v1/dialogs?limit=1&q=иванов&cursor={cursor}", _me);
        Assert.Equal([_boris], Peers(second.Body));
        Assert.Equal(JsonValueKind.Null, second.Body.GetProperty("nextCursor").ValueKind);

        // A found row is the row of the list: the last message and the unread number stay right.
        await WriteAsync(_boris, _me, "Ответ");
        var row = (await GetAsync("/api/v1/dialogs?q=борис", _me)).Body.GetProperty("items")[0];
        Assert.Equal("Ответ", row.GetProperty("lastMessage").GetProperty("text").GetString());
        Assert.Equal(1, row.GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task OnlyOnesOwnDialogsAreSearchedAndOnlyByTheOtherPerson()
    {
        await WriteAsync(_vera, _boris);
        Assert.Equal([_boris, _me], await FoundAsync("", _vera));
        // Gleb has a dialog with Anna alone: Boris and Vera exist and write to each other, but not to him.
        Assert.Empty(await FoundAsync("иванов", _percent));
        Assert.Empty(await FoundAsync("Анна", _me));
        Assert.Equal([_me], await FoundAsync("Анна", _percent));
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/dialogs?q=борис", null)).Status);
    }

    [Fact]
    public async Task ASearchLongerThan50CharactersIsRefused()
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/api/v1/dialogs?q={new string('я', 50)}", _me)).Status);
        var refused = await GetAsync($"/api/v1/dialogs?q={new string('я', 51)}", _me);
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.True(refused.Body.GetProperty("errors").TryGetProperty("q", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync("/api/v1/dialogs?q=борис&cursor=nonsense", _me)).Status);
    }

    [Fact]
    public async Task AFrozenPersonIsFoundAsTheListShowsThemAndAnErasedOneIsNot()
    {
        await ChangeBlogAsync(_boris, blog => blog.Freeze(api.Time.GetUtcNow()));
        Assert.Equal([_boris], await FoundAsync("борис"));
        await ChangeBlogAsync(_boris, blog => blog.Erase(api.Time.GetUtcNow()));
        Assert.Empty(await FoundAsync("борис"));
        Assert.Contains(_boris, await FoundAsync(""));
    }

    private async Task<Guid[]> FoundAsync(string q, Guid? account = null)
    {
        var answer = await GetAsync($"/api/v1/dialogs?q={Uri.EscapeDataString(q)}", account ?? _me);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return Peers(answer.Body);
    }

    private static Guid[] Peers(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("peer").GetProperty("accountId").GetGuid())];

    private async Task<Guid> PersonAsync(int number, string name, string nickname)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(number)),
            CreatedAt = api.Time.GetUtcNow(),
        };
        var email = $"dm-search-{number}@example.com";
        account.ConfirmEmail(email, email, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IBlogDirectory>().EnsurePersonalBlogAsync(account.Id, Ct);
        }

        await ChangeBlogAsync(account.Id, blog =>
        {
            blog.Rename(name);
            blog.SetNickname(nickname);
        });
        return account.Id;
    }

    private async Task ChangeBlogAsync(Guid owner, Action<Subsite> change)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlogsDbContext>();
        change(await db.Subsites.SingleAsync(s => s.OwnerAccountId == owner && s.Type == SubsiteType.Personal, Ct));
        await db.SaveChangesAsync(Ct);
    }

    private async Task WriteAsync(Guid from, Guid to, string text = "Привет")
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/dialogs/with/{to}/messages")
        {
            Content = JsonContent.Create(new { text }),
        };
        request.As(from.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string path, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}
