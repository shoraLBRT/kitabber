using Platform.Modules.Identity.Merge;

namespace Platform.Modules.Identity.IntegrationTests.Merge;

/// <summary>
/// The rules of the merge plan (E18-06, ADR-0269, п. 3–4) without a database: who is the same person, what conflicts
/// and what is rejected.
/// </summary>
public sealed class AccountMergeRulesTests
{
    private static readonly Guid _anna = Guid.CreateVersion7();
    private static readonly Guid _boris = Guid.CreateVersion7();
    private static readonly Guid _pending = Guid.CreateVersion7();

    private static readonly KnownAccount[] _known =
    [
        new(_anna, "anna@example.com", true, false, new Dictionary<string, string> { ["yandex"] = "y-anna" }),
        new(_boris, "boris@example.com", true, false, new Dictionary<string, string> { ["vk"] = "vk-boris" }),
        new(_pending, "pending@example.com", false, false, new Dictionary<string, string>()),
    ];

    [Fact]
    public void ConfirmedEmailsOnBothSidesAreOnePerson()
    {
        var row = Single(new ExportedAccount("1", "Anna@Example.com", true, [new("google", "g-anna")]));

        Assert.Equal(MergeOutcomes.Match, row.Outcome);
        Assert.Equal(_anna, row.AccountId);
        Assert.Equal(["email"], row.MatchedBy);
        Assert.Equal(["google"], row.Link);
        Assert.Empty(row.Issues);
    }

    [Fact]
    public void PairMatchesWithoutAnEmailAndBringsTheEmailOfAnAccountThatHasNone()
    {
        var known = new KnownAccount(Guid.CreateVersion7(), null, false, false,
            new Dictionary<string, string> { ["telegram"] = "tg-1" });

        var row = AccountMergeRules.Plan(
            [new ExportedAccount("1", "new@example.com", true, [new("telegram", "tg-1")])], [known]).Single();

        Assert.Equal(MergeOutcomes.Match, row.Outcome);
        Assert.Equal(known.Id, row.AccountId);
        Assert.Equal(["identity:telegram"], row.MatchedBy);
        Assert.Equal(["email"], row.Link);
    }

    [Fact]
    public void NothingMatchingIsANewAccount()
    {
        var row = Single(new ExportedAccount("1", "stranger@example.com", true, [new("vk", "vk-stranger")]));

        Assert.Equal(MergeOutcomes.New, row.Outcome);
        Assert.Null(row.AccountId);
        Assert.Empty(row.Issues);
    }

    [Fact]
    public void UnconfirmedEmailOnEitherSideIsNotABasisButAConflict()
    {
        var there = Single(new ExportedAccount("1", "anna@example.com", false, null));
        var here = Single(new ExportedAccount("2", "pending@example.com", true, null));
        var unconfirmedStranger = Single(new ExportedAccount("3", "nobody@example.com", false, null));

        Assert.Equal(MergeOutcomes.Conflict, there.Outcome);
        Assert.Equal(MergeIssues.EmailUnconfirmedThere, there.Issues.Single().Code);
        Assert.Equal([_anna], there.Issues.Single().Accounts);
        Assert.Equal(MergeOutcomes.Conflict, here.Outcome);
        Assert.Equal(MergeIssues.EmailUnconfirmedHere, here.Issues.Single().Code);
        Assert.Equal(MergeOutcomes.New, unconfirmedStranger.Outcome);
    }

    [Fact]
    public void EmailAndPairOfDifferentAccountsDisagree()
    {
        var row = Single(new ExportedAccount("1", "anna@example.com", true, [new("vk", "vk-boris")]));

        Assert.Equal(MergeOutcomes.Conflict, row.Outcome);
        Assert.Null(row.AccountId);
        var issue = row.Issues.Single();
        Assert.Equal(MergeIssues.AccountsDisagree, issue.Code);
        Assert.Equal(new[] { _anna, _boris }.Order(), issue.Accounts!.Order());
        Assert.Equal(["email", "identity:vk"], row.MatchedBy);
    }

    [Fact]
    public void ProviderAlreadyLinkedWithAnotherSubjectIsNotReplaced()
    {
        var row = Single(new ExportedAccount("1", "anna@example.com", true, [new("yandex", "y-other")]));

        Assert.Equal(MergeOutcomes.Conflict, row.Outcome);
        Assert.Equal(_anna, row.AccountId);
        Assert.Equal(MergeIssues.ProviderTaken, row.Issues.Single().Code);
        Assert.Equal("yandex", row.Issues.Single().Provider);
        Assert.Empty(row.Link);
    }

    [Fact]
    public void PairMatchWithAnotherConfirmedEmailNeedsADecision()
    {
        var row = Single(new ExportedAccount("1", "anna.work@example.com", true, [new("yandex", "y-anna")]));

        Assert.Equal(MergeOutcomes.Conflict, row.Outcome);
        Assert.Equal(MergeIssues.EmailsDiffer, row.Issues.Single().Code);
    }

    [Fact]
    public void AccountBeingDeletedIsNotJoined()
    {
        var leaving = new KnownAccount(Guid.CreateVersion7(), "leaving@example.com", true, true,
            new Dictionary<string, string>());

        var row = AccountMergeRules.Plan([new ExportedAccount("1", "leaving@example.com", true, null)], [leaving]).Single();

        Assert.Equal(MergeOutcomes.Conflict, row.Outcome);
        Assert.Equal(MergeIssues.AccountBeingDeleted, row.Issues.Single().Code);
    }

    [Fact]
    public void DuplicatesInsideTheExportAreConflicts()
    {
        var rows = AccountMergeRules.Plan(
        [
            new ExportedAccount("1", "twin@example.com", true, [new("vk", "vk-twin")]),
            new ExportedAccount("2", "TWIN@example.com", true, [new("vk", "vk-twin")]),
            new ExportedAccount("3", null, false, [new("google", "g-1"), new("google", "g-2")]),
        ], _known);

        Assert.All(rows, r => Assert.Equal(MergeOutcomes.Conflict, r.Outcome));
        Assert.Equal(
            [MergeIssues.DuplicateEmailInExport, MergeIssues.DuplicateIdentityInExport],
            rows[0].Issues.Select(i => i.Code));
        Assert.Equal(MergeIssues.TwoIdentitiesOfProvider, rows[2].Issues.Single().Code);
    }

    [Theory]
    [InlineData(null, "a@example.com", "yandex", "s", MergeIssues.InvalidId)]
    [InlineData(" ", "a@example.com", "yandex", "s", MergeIssues.InvalidId)]
    [InlineData("1", "not-an-email", "yandex", "s", MergeIssues.InvalidEmail)]
    [InlineData("1", "a@example.com", "Yandex!", "s", MergeIssues.InvalidIdentity)]
    [InlineData("1", "a@example.com", "yandex", " padded ", MergeIssues.InvalidIdentity)]
    public void MalformedRowIsRejected(string? id, string email, string provider, string subject, string code)
    {
        var row = Single(new ExportedAccount(id, email, true, [new(provider, subject)]));

        Assert.Equal(MergeOutcomes.Rejected, row.Outcome);
        Assert.Equal(code, row.Issues.Single().Code);
    }

    [Fact]
    public void SecondRowWithTheSameIdIsRejected()
    {
        var rows = AccountMergeRules.Plan(
            [new ExportedAccount("7", "a@example.com", true, null), new ExportedAccount("7", "b@example.com", true, null)],
            _known);

        Assert.Equal(MergeOutcomes.New, rows[0].Outcome);
        Assert.Equal(MergeOutcomes.Rejected, rows[1].Outcome);
        Assert.Equal(MergeIssues.DuplicateId, rows[1].Issues.Single().Code);
    }

    [Fact]
    public void ExportWithoutTheFormatOrTheListCannotBePlanned()
    {
        Assert.NotNull(AccountMergePlanner.Validate(null));
        Assert.NotNull(AccountMergePlanner.Validate(new AccountExport("account-export/v0", "p", [])));
        Assert.NotNull(AccountMergePlanner.Validate(new AccountExport(AccountExport.FormatV1, "", [])));
        Assert.NotNull(AccountMergePlanner.Validate(new AccountExport(AccountExport.FormatV1, "p", null)));
        Assert.Null(AccountMergePlanner.Validate(new AccountExport(AccountExport.FormatV1, "p", [])));
    }

    private static MergeRow Single(ExportedAccount account) => AccountMergeRules.Plan([account], _known).Single();
}
