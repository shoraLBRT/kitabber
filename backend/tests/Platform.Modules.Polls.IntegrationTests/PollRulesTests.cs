using Platform.Modules.Polls.Contracts;

namespace Platform.Modules.Polls.IntegrationTests;

/// <summary>The rules of polls apart from the database (E05-16, ADR-0146): a vote, the lock of a voted poll, the counts.</summary>
public sealed class PollRulesTests
{
    private static readonly Guid _author = Guid.CreateVersion7();
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();

    [Fact]
    public void AVoteTakesOneOptionOfThePoll()
    {
        var poll = Poll(multiple: false);

        Assert.Null(PollRules.VoteProblem(poll, [_a]));
        Assert.NotNull(PollRules.VoteProblem(poll, [_a, _b]));
        Assert.NotNull(PollRules.VoteProblem(poll, []));
        Assert.NotNull(PollRules.VoteProblem(poll, null));
        Assert.NotNull(PollRules.VoteProblem(poll, [Guid.CreateVersion7()]));
    }

    [Fact]
    public void AMultipleChoiceVoteTakesSeveralOptionsEachOnce()
    {
        var poll = Poll(multiple: true);

        Assert.Null(PollRules.VoteProblem(poll, [_a, _b]));
        Assert.NotNull(PollRules.VoteProblem(poll, [_a, _a]));
    }

    [Fact]
    public void TheResultsGoToVotersAndTheAuthorOnly()
    {
        var poll = Poll(multiple: false);
        var reader = Guid.CreateVersion7();

        Assert.False(PollRules.MaySeeResults(poll, null, hasVoted: false));
        Assert.False(PollRules.MaySeeResults(poll, reader, hasVoted: false));
        Assert.True(PollRules.MaySeeResults(poll, reader, hasVoted: true));
        Assert.True(PollRules.MaySeeResults(poll, _author, hasVoted: false));
    }

    [Fact]
    public void TheResultsKeepTheOrderOfOptionsAndRoundTheShares()
    {
        var results = PollRules.Results(Poll(multiple: false), 3, new Dictionary<Guid, int> { [_b] = 2, [_a] = 1 });

        Assert.Equal(3, results.Voters);
        Assert.Equal([new PollOptionResult(_a, 1, 33), new PollOptionResult(_b, 2, 67)], results.Options);
        Assert.Equal(0, PollRules.Percent(0, 0));
        Assert.Equal(50, PollRules.Percent(1, 2));
        Assert.Equal(100, PollRules.Percent(2, 2));
    }

    [Fact]
    public void OnlyTheSameQuestionOptionsAndSettingsLeaveAPollUnchanged()
    {
        var poll = Poll(multiple: false);
        PollDraft Draft(string question = "Чай или кофе?", string b = "Кофе", bool anonymous = false, bool multiple = false) =>
            new(poll.Id, question, [new PollOptionDraft(_a, "Чай"), new PollOptionDraft(_b, b)], anonymous, multiple);

        Assert.True(PollRules.IsUnchanged(poll, Draft()));
        Assert.False(PollRules.IsUnchanged(poll, Draft(question: "Кофе или чай?")));
        Assert.False(PollRules.IsUnchanged(poll, Draft(b: "Какао")));
        Assert.False(PollRules.IsUnchanged(poll, Draft(anonymous: true)));
        Assert.False(PollRules.IsUnchanged(poll, Draft(multiple: true)));
        Assert.False(PollRules.IsUnchanged(
            poll, new PollDraft(poll.Id, "Чай или кофе?", [new PollOptionDraft(_b, "Кофе"), new PollOptionDraft(_a, "Чай")], false, false)));
        Assert.False(PollRules.IsUnchanged(
            poll, new PollDraft(poll.Id, "Чай или кофе?", [new PollOptionDraft(_a, "Чай"), new PollOptionDraft(null, "Кофе")], false, false)));
    }

    private static Poll Poll(bool multiple)
    {
        var id = Guid.CreateVersion7();
        return new Poll
        {
            Id = id,
            PostId = Guid.CreateVersion7(),
            AuthorAccountId = _author,
            Question = "Чай или кофе?",
            Multiple = multiple,
            Options =
            [
                new PollOption { Id = _b, PollId = id, Position = 1, Text = "Кофе" },
                new PollOption { Id = _a, PollId = id, Position = 0, Text = "Чай" },
            ],
        };
    }
}
