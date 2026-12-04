using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>E15-04 (ADR-0169) without a database: the reasons, the checks of a request and the rights of the kinds.</summary>
public sealed class ModerationRulesTests
{
    [Fact]
    public void EveryReversibleKindHasARightOfTheMatrix()
    {
        Assert.Equal(SanctionKinds.Reversible.Order(), ModerationEndpoints.KindPermissions.Keys.Order());
        Assert.All(ModerationEndpoints.KindPermissions.Values, permission =>
            Assert.Contains(Permissions.All, p => p.Name == permission));
        Assert.Equal(Roles.Admin, Permissions.All.Single(p => p.Name == Permissions.PostsPurge).MinimumRole);
        Assert.Equal(Roles.Moderator, Permissions.All.Single(p => p.Name == Permissions.PostsDelete).MinimumRole);
    }

    [Fact]
    public void ALegalBlockIsAnAdminsAndNeedsWhoAskedAndTheDocument()
    {
        Assert.Equal(Roles.Admin, Permissions.All.Single(p => p.Name == Permissions.PostsLegalBlock).MinimumRole);
        Assert.DoesNotContain(SanctionKinds.LegalBlock, SanctionKinds.Reversible);
        Assert.Equal("3", SanctionReasons.Find(ModerationEndpoints.LegalBlockReason)?.Rule);
        Assert.Empty(ModerationEndpoints.LegalBlockProblems(new LegalBlockRequest("Суд", "Решение № 2-1", null)));
        Assert.Equal(
            ["authority", "document"],
            ModerationEndpoints.LegalBlockProblems(new LegalBlockRequest(" ", null, null)).Keys.Order());
        Assert.Equal(
            ["authority", "document", "note"],
            ModerationEndpoints.LegalBlockProblems(new LegalBlockRequest(
                new string('а', ModerationDbContext.AuthorityMaxLength + 1),
                new string('б', ModerationDbContext.DocumentMaxLength + 1),
                new string('в', ModerationDbContext.NoteMaxLength + 1))).Keys.Order());
    }

    [Fact]
    public void ReasonsAreTheCategoriesOfTheContentPolicyWithUniqueCodes()
    {
        Assert.Equal(SanctionReasons.All.Count, SanctionReasons.All.Select(r => r.Code).Distinct().Count());
        Assert.Equal("Спам и обман", SanctionReasons.Find("spam")?.Title);
        // Every reason but «Другое» stands on its own point of the rules (E15-16, ADR-0190): the categories in order.
        Assert.Equal(
            ["1", "2", "3", "4", "5", null],
            SanctionReasons.All.Select(r => r.Rule));
        Assert.Null(SanctionReasons.Find(SanctionReasons.Other)?.Rule);
        Assert.Equal("explicit", AntispamReview.ReasonOf(SpamContentKinds.Image));
        Assert.Equal("spam", AntispamReview.ReasonOf(SpamContentKinds.Comment));
        Assert.Null(SanctionReasons.Find("nonsense"));
        Assert.Null(SanctionReasons.Find(null));
    }

    [Fact]
    public void ARequestNeedsAKnownReasonAndANoteForOther()
    {
        Assert.Empty(ModerationEndpoints.Problems(new SanctionRequest("spam", null)));
        Assert.Empty(ModerationEndpoints.Problems(new SanctionRequest("other", "Не по теме")));
        Assert.Contains("reason", ModerationEndpoints.Problems(null).Keys);
        Assert.Contains("reason", ModerationEndpoints.Problems(new SanctionRequest("nonsense", null)).Keys);
        Assert.Contains("note", ModerationEndpoints.Problems(new SanctionRequest("other", "   ")).Keys);
        Assert.Contains("note", ModerationEndpoints.Problems(
            new SanctionRequest("spam", new string('a', ModerationDbContext.NoteMaxLength + 1))).Keys);
    }

    // E15-05, ADR-0171.
    [Fact]
    public void EveryKindOfABanHasARightOfAModerator()
    {
        Assert.Equal(RestrictionKinds.All.Order(), ModerationEndpoints.BanPermissions.Keys.Order());
        Assert.All(ModerationEndpoints.BanPermissions.Values, permission =>
            Assert.Equal(Roles.Moderator, Permissions.All.Single(p => p.Name == permission).MinimumRole));
        Assert.Equal("ban_messages", RestrictionKinds.JournalKind(RestrictionKinds.Messages));
    }

    // E15-05, ADR-0171.
    [Fact]
    public void ABanNeedsAReasonAndATermInTheFuture()
    {
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        Assert.Empty(ModerationEndpoints.Problems(new BanRequest("spam", null, now.AddDays(1)), now));
        Assert.Empty(ModerationEndpoints.Problems(new BanRequest("abuse", null, null), now));
        Assert.Equal(["until"], ModerationEndpoints.Problems(new BanRequest("spam", null, now), now).Keys);
        Assert.Contains("reason", ModerationEndpoints.Problems(new BanRequest("nonsense", null, null), now).Keys);
        Assert.Contains("note", ModerationEndpoints.Problems(new BanRequest("other", null, null), now).Keys);
    }

    // E15-05, ADR-0171: a term ends the ban by itself; a lift ends it at once; a ban for good holds until lifted.
    [Fact]
    public void ABanHoldsUntilItsTermOrItsLift()
    {
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var termed = Ban.Put(Guid.NewGuid(), RestrictionKinds.General, now.AddHours(1), "spam", null, Guid.NewGuid(), now);
        var forGood = Ban.Put(Guid.NewGuid(), RestrictionKinds.Messages, null, "spam", null, Guid.NewGuid(), now);

        Assert.True(termed.HoldsAt(now.AddMinutes(59)));
        Assert.False(termed.HoldsAt(now.AddHours(1)));
        Assert.True(forGood.HoldsAt(now.AddYears(10)));
        forGood.Lift(Guid.NewGuid(), now.AddDays(1));
        Assert.False(forGood.HoldsAt(now.AddDays(1)));
    }
}
