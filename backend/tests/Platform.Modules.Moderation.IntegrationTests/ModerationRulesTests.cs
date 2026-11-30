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
    public void ReasonsAreTheCategoriesOfTheContentPolicyWithUniqueCodes()
    {
        Assert.Equal(SanctionReasons.All.Count, SanctionReasons.All.Select(r => r.Code).Distinct().Count());
        Assert.Equal("Спам и обман", SanctionReasons.Find("spam")?.Title);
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
}
