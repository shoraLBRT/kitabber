using System.Text;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Identity.IntegrationTests.Access;

/// <summary>
/// E15-01: the permission matrix of spec §3 as code (ADR-0168) — what each role may do, the ladder of the roles, and
/// docs/PERMISSIONS.md generated from it. <c>UPDATE_PERMISSIONS_DOC=1</c> rewrites the table of the document.
/// </summary>
public sealed class PermissionMatrixTests
{
    private const string _begin = "<!-- permissions:begin -->";
    private const string _end = "<!-- permissions:end -->";

    private static readonly string[] _guest = [Permissions.ContentRead];

    private static readonly string[] _user =
    [
        .. _guest, Permissions.ContentWrite, Permissions.ReactionsSet, Permissions.SubscriptionsManage,
        Permissions.BookmarksManage, Permissions.MessagesWrite, Permissions.ReportsCreate, Permissions.PreferencesManage,
    ];

    private static readonly string[] _topicModerator =
        [.. _user, Permissions.TopicPostsRemove, Permissions.TopicPostsPin, Permissions.TopicCommentsDelete];

    private static readonly string[] _moderator =
    [
        .. _topicModerator, Permissions.ReportsHandle, Permissions.AccountsBan, Permissions.MessagesBan,
        Permissions.PostsUnpublish,
        Permissions.PostsDelete,
        Permissions.FeedsExclude, Permissions.PostsWarn, Permissions.ReviewQueue,
        Permissions.AccountsView,
    ];

    private static readonly string[] _editor = [.. _moderator, Permissions.EditorialPublish, Permissions.HomePin];

    private static readonly string[] _admin =
    [
        .. _editor, Permissions.RolesManage, Permissions.AuditRead, Permissions.PostsPurge, Permissions.PostsLegalBlock,
        Permissions.TopicsManage,
        Permissions.DictionariesManage, Permissions.AchievementsManage, Permissions.SettingsManage,
        Permissions.AntispamManage, Permissions.AccountsPrivateView, Permissions.MetricsView,
        Permissions.BlogsVerify,
    ];

    public static TheoryData<string, string[]> RoleRights => new()
    {
        { Roles.Guest, _guest },
        { Roles.User, _user },
        { Roles.TopicModerator, _topicModerator },
        { Roles.Moderator, _moderator },
        { Roles.Editor, _editor },
        { Roles.Admin, _admin },
    };

    [Theory]
    [MemberData(nameof(RoleRights))]
    public void EachRoleHasExactlyTheRightsOfTheSpec(string role, string[] expected)
    {
        Assert.Equal(expected, Permissions.Of(role));
        foreach (var permission in Permissions.All)
        {
            Assert.Equal(expected.Contains(permission.Name), Permissions.Allows(role, permission.Name));
        }
    }

    [Fact]
    public void EachRoleHasEveryRightOfTheRolesBelowIt()
    {
        for (var i = 1; i < Roles.All.Count; i++)
        {
            Assert.True(Roles.All[i].Rank > Roles.All[i - 1].Rank);
            Assert.Superset(
                Permissions.Of(Roles.All[i - 1].Name).ToHashSet(StringComparer.Ordinal),
                Permissions.Of(Roles.All[i].Name).ToHashSet(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void OnlyPlatformRolesAreGrantedAndTopicModeratorsStayInBlogs()
    {
        Assert.Equal([Roles.Moderator, Roles.Editor, Roles.Admin], Roles.Assignable);
        Assert.False(Roles.IsAssignable(Roles.TopicModerator));
        Assert.False(Roles.IsAssignable(Roles.User));
        Assert.False(Roles.IsAssignable("Admin"));
        Assert.Equal(-1, Roles.RankOf("owner"));
        // A topic moderator's rights hold in their own topic only: everywhere, they need a platform moderator.
        var topicRight = Permissions.All.Single(p => p.Name == Permissions.TopicPostsRemove);
        Assert.True(topicRight.TopicScoped);
        Assert.False(Permissions.AllowsEverywhere(Roles.RankOf(Roles.TopicModerator), topicRight));
        Assert.True(Permissions.AllowsEverywhere(Roles.RankOf(Roles.Moderator), topicRight));
    }

    [Fact]
    public void RightsAndPoliciesAreUniqueAndNamedConsistently()
    {
        Assert.Equal(Permissions.All.Count, Permissions.All.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(Permissions.All, p =>
        {
            Assert.Matches("^[a-z]+(\\.[a-z]+)+$", p.Name);
            Assert.True(Roles.RankOf(p.MinimumRole) >= 0, p.Name);
            Assert.Equal(p.TopicScoped, p.MinimumRole == Roles.TopicModerator);
            Assert.Equal("permission:" + p.Name, Permissions.Policy(p.Name));
        });
        Assert.Throws<ArgumentException>(() => Permissions.Allows(Roles.Admin, "posts.everything"));
    }

    [Fact]
    public void DocumentTableMatchesTheMatrix()
    {
        var path = Path.Combine(RepositoryRoot(), "docs", "PERMISSIONS.md");
        var document = File.ReadAllText(path).ReplaceLineEndings("\n");
        var start = document.IndexOf(_begin, StringComparison.Ordinal);
        var end = document.IndexOf(_end, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"docs/PERMISSIONS.md has no {_begin} … {_end} section");
        var current = document[(start + _begin.Length)..end].Trim('\n');
        var expected = Table();
        if (current != expected && Environment.GetEnvironmentVariable("UPDATE_PERMISSIONS_DOC") == "1")
        {
            File.WriteAllText(path, document[..(start + _begin.Length)] + "\n" + expected + "\n" + document[end..]);
            return;
        }

        Assert.True(current == expected, "docs/PERMISSIONS.md is out of date: run the test with UPDATE_PERMISSIONS_DOC=1");
    }

    [Theory]
    [InlineData("list", "all")]
    [InlineData("grant", "a@example.com")]
    [InlineData("grant", "a@example.com", "admin", "extra")]
    [InlineData("promote", "a@example.com", "admin")]
    public async Task WrongCommandPrintsTheUsage(params string[] words)
    {
        using var error = new StringWriter();
        Assert.Equal(2, await RoleCommand.RunAsync(new AccountRoles(null!, TimeProvider.System), words, TextWriter.Null, error,
            TestContext.Current.CancellationToken));
        Assert.Contains(RoleCommand.Usage, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("topic_moderator")]
    [InlineData("user")]
    [InlineData("Admin")]
    public async Task CommandRefusesARoleThatIsNotGranted(string role)
    {
        using var error = new StringWriter();

        var exit = await RoleCommand.RunAsync(new AccountRoles(null!, TimeProvider.System), ["grant", "a@example.com", role],
            TextWriter.Null, error, TestContext.Current.CancellationToken);

        Assert.Equal(2, exit);
        Assert.Contains($"Unknown role '{role}'. Known: moderator, editor, admin", error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The table of docs/PERMISSIONS.md, rendered from <see cref="Permissions.All"/>.</summary>
    private static string Table()
    {
        var text = new StringBuilder();
        text.Append("| Право | Что разрешает |");
        foreach (var role in Roles.All)
        {
            text.Append(' ').Append(role.Title).Append(" |");
        }

        text.Append("\n| --- | --- |");
        foreach (var _ in Roles.All)
        {
            text.Append(" :-: |");
        }

        foreach (var permission in Permissions.All)
        {
            text.Append("\n| `").Append(permission.Name).Append("` | ").Append(permission.Description).Append(" |");
            foreach (var role in Roles.All)
            {
                var cell = !Permissions.Allows(role.Name, permission.Name) ? "—"
                    : permission.TopicScoped && role.Name == Roles.TopicModerator ? "в своей теме"
                    : "да";
                text.Append(' ').Append(cell).Append(" |");
            }
        }

        return text.ToString();
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "backend", "Platform.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("repository root (backend/Platform.slnx) not found");
    }
}
