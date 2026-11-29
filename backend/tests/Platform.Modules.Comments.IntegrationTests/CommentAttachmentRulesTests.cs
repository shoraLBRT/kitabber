using Platform.Modules.Media.Contracts;
using Platform.Testing.Time;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>E09-10: the limits and the ownership check of a comment's attachments (ADR-0139). No database.</summary>
public sealed class CommentAttachmentRulesTests
{
    private static readonly DateTimeOffset _now = TestClock.Create().GetUtcNow();
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _stranger = Guid.CreateVersion7(_now.AddSeconds(1));

    private readonly Library _media = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UpToFourOwnImagesAreKeptInTheirOrder()
    {
        CommentAttachmentInput[] inputs = [.. Enumerable.Range(0, 4).Select(_ => Image(_author))];

        var (problems, kept) = await CommentAttachments.CheckAsync(inputs, _author, _media, Ct);

        Assert.Empty(problems);
        var rows = CommentAttachments.Rows(Guid.NewGuid(), kept).ToList();
        Assert.Equal(inputs.Select(i => i.Media), rows.Select(r => r.MediaId));
        Assert.Equal([0, 1, 2, 3], rows.Select(r => r.Position));
        Assert.All(rows, r => Assert.Equal(CommentAttachmentKind.Image, r.Kind));
        Assert.All(rows, r => Assert.Equal((640, 480), (r.Width!.Value, r.Height!.Value)));
    }

    [Fact]
    public async Task OneVideoIsKeptWithoutASize()
    {
        var video = Video(_author);

        var (problems, kept) = await CommentAttachments.CheckAsync([video], _author, _media, Ct);

        Assert.Empty(problems);
        var row = Assert.Single(CommentAttachments.Rows(Guid.NewGuid(), kept));
        Assert.Equal(CommentAttachmentKind.Video, row.Kind);
        Assert.Null(row.Width);
    }

    [Fact]
    public async Task FiveImagesAreRefused()
    {
        CommentAttachmentInput[] inputs = [.. Enumerable.Range(0, 5).Select(_ => Image(_author))];

        var (problems, _) = await CommentAttachments.CheckAsync(inputs, _author, _media, Ct);

        Assert.Equal(["attachments"], problems.Keys);
    }

    [Fact]
    public async Task AVideoTakesNoOtherAttachment()
    {
        var (twoVideos, _) = await CommentAttachments.CheckAsync(
            [Video(_author), Video(_author)], _author, _media, Ct);
        var (mixed, _) = await CommentAttachments.CheckAsync([Image(_author), Video(_author)], _author, _media, Ct);

        Assert.Equal(["attachments"], twoVideos.Keys);
        Assert.Equal(["attachments"], mixed.Keys);
    }

    [Fact]
    public async Task SomeoneElsesFileAnUnknownOneAndAnotherKindAreRefused()
    {
        var file = Guid.NewGuid();
        _media.Files[file] = new MediaFileSummary(file, _author, MediaFileKind.File, "application/pdf");
        CommentAttachmentInput[] inputs = [Image(_stranger), new(Guid.NewGuid(), 10, 10), new(file, 10, 10)];

        var (problems, kept) = await CommentAttachments.CheckAsync(inputs, _author, _media, Ct);

        Assert.Equal(
            ["attachments[0].media", "attachments[1].media", "attachments[2].media"],
            problems.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(kept);
    }

    [Fact]
    public async Task AnImageNeedsItsSizeAndAFileGoesOnce()
    {
        var image = Image(_author);
        CommentAttachmentInput[] inputs = [image with { Width = null }, Image(_author) with { Height = 0 }, image];

        var (problems, _) = await CommentAttachments.CheckAsync(inputs, _author, _media, Ct);

        Assert.Equal(
            ["attachments[0].width", "attachments[1].width", "attachments[2].media"],
            problems.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ACommentWithAttachmentsMayGoWithoutText()
    {
        var comment = Comment.CreateNative(_author, Guid.NewGuid(), parent: null, "  ", _now, attached: true);
        comment.Edit("", _now, attached: true);

        Assert.Equal(string.Empty, comment.Text);
        Assert.Throws<ArgumentException>(() => Comment.CreateNative(_author, Guid.NewGuid(), null, " ", _now));
    }

    private CommentAttachmentInput Image(Guid owner)
    {
        var id = Guid.NewGuid();
        _media.Files[id] = new MediaFileSummary(id, owner, MediaFileKind.Image, "image/gif");
        return new CommentAttachmentInput(id, 640, 480);
    }

    private CommentAttachmentInput Video(Guid owner)
    {
        var id = Guid.NewGuid();
        _media.Files[id] = new MediaFileSummary(id, owner, MediaFileKind.Video, "video/mp4");
        return new CommentAttachmentInput(id);
    }

    /// <summary>The Media module's contract over a dictionary.</summary>
    private sealed class Library : IMediaLibrary
    {
        public Dictionary<Guid, MediaFileSummary> Files { get; } = [];

        public Task<MediaFileSummary?> FindAsync(Guid mediaId, CancellationToken cancellationToken) =>
            Task.FromResult(Files.GetValueOrDefault(mediaId));

        public Task<IReadOnlyDictionary<Guid, Uri>> ImageUrlsAsync(
            IReadOnlyCollection<Guid> mediaIds, ImageVariant variant, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>>> ImageSourcesAsync(
            IReadOnlyCollection<Guid> mediaIds, IReadOnlyList<ImageVariant> variants, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, ImagePreview>> ImagePreviewsAsync(
            IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, ImageLoop>> ImageLoopsAsync(
            IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
