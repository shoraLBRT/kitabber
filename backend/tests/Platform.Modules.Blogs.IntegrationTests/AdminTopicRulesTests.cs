namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>E15-12 (ADR-0176): what the administration may do to a topic, without a database.</summary>
public sealed class AdminTopicRulesTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OnlyATopicIsHiddenAndAMergedTopicStaysHidden()
    {
        var topic = Topic("kino");
        var personal = Subsite.CreatePersonal(Guid.CreateVersion7(_at), _at);

        topic.SetHiddenByAdmin(true);
        Assert.True(topic.HiddenByAdmin);
        topic.SetHiddenByAdmin(false);
        Assert.False(topic.HiddenByAdmin);
        Assert.Throws<InvalidOperationException>(() => personal.SetHiddenByAdmin(true));

        var into = Topic("cinema");
        Assert.Equal("kino", topic.MergeInto(into.Id));
        Assert.True(topic.HiddenByAdmin);
        Assert.Null(topic.Nickname);
        Assert.Equal(into.Id, topic.MergedIntoId);
        Assert.Throws<InvalidOperationException>(() => topic.SetHiddenByAdmin(false));
        Assert.Throws<InvalidOperationException>(() => topic.MergeInto(into.Id));
        Assert.Throws<InvalidOperationException>(() => topic.RenameByAdmin("Кино", "kino"));
    }

    [Fact]
    public void ATopicIsNotMergedIntoItself()
    {
        var topic = Topic("kino");

        Assert.Throws<ArgumentException>(() => topic.MergeInto(topic.Id));
        Assert.Throws<ArgumentException>(() => topic.MergeInto(Guid.Empty));
        Assert.Null(topic.MergedIntoId);
    }

    [Fact]
    public void TheAdministrationRenamesWithoutTheWaitBetweenChangesOfTheAddress()
    {
        var topic = Topic("kino");

        Assert.Equal("kino", topic.RenameByAdmin("Фильмы", "films"));
        Assert.Equal("films", topic.RenameByAdmin("Сериалы", "serials"));
        Assert.Null(topic.RenameByAdmin("Кино", "Serials"));
        Assert.Equal(("Кино", "serials"), (topic.Name, topic.Nickname));
        Assert.Null(topic.NicknameChangedAt);
        Assert.Throws<ArgumentException>(() => topic.RenameByAdmin("Кино", "1bad"));
    }

    private static Subsite Topic(string nickname) =>
        Subsite.CreateTopic("Кино", nickname, Guid.CreateVersion7(_at), _at);
}
