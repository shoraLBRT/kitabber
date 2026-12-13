using System.Net.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Http.Outbound;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.UrlImports;

namespace Platform.Modules.Media.IntegrationTests.UrlImports;

/// <summary>
/// E06-09 (ADR-0143): the downloader with the real <see cref="SafeHttp"/> handler against a local site on loopback, no
/// Docker and no network. A picture is downloaded and recognised by its bytes; a link or a redirect that points inside
/// is refused before any connection; anything that is not a picture, or is larger than the image limit, is refused.
/// </summary>
public sealed class RemoteImageDownloadTests : IAsyncLifetime
{
    private PictureSite _site = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _site = await PictureSite.StartAsync(Ct);

    public async ValueTask DisposeAsync() => await _site.DisposeAsync();

    [Fact]
    public async Task APictureIsDownloadedAndItsFormatComesFromItsBytesNotTheHeader()
    {
        // Served as application/octet-stream.
        var download = await Downloader().DownloadAsync(_site.Url("/pictures/cat.png"), Ct);

        Assert.Null(download.Failure);
        Assert.Equal(FileFormats.Png, download.Image!.Format);
        Assert.Equal(PictureSite.Png, download.Image.Bytes);
    }

    [Fact]
    public async Task ARedirectToAPictureIsFollowedAndTheFinalAddressIsKept()
    {
        var download = await Downloader().DownloadAsync(_site.Url("/to-cat"), Ct);

        Assert.Equal(_site.Url("/pictures/cat.png"), download.Image!.Url);
    }

    [Theory]
    [InlineData("/pictures/fake.png")]
    [InlineData("/pictures/report.pdf")]
    [InlineData("/pictures/empty.png")]
    public async Task WhatIsNotAPictureIsRefusedWhateverItsNameAndContentType(string path)
    {
        // An HTML page and a PDF named .png and served as image/png, and an empty body.
        var download = await Downloader().DownloadAsync(_site.Url(path), Ct);

        Assert.Equal(RemoteImageFailure.UnsupportedType, download.Failure);
        Assert.Null(download.Image);
    }

    [Theory]
    [InlineData("/pictures/big.png")]
    [InlineData("/pictures/endless.png")]
    [InlineData("/pictures/bomb.png")]
    public async Task APictureOverTheImageLimitIsRefusedAnnouncedOrCountedAfterDecompression(string path)
    {
        var download = await Downloader().DownloadAsync(_site.Url(path), Ct);

        Assert.Equal(RemoteImageFailure.TooLarge, download.Failure);
        Assert.Equal(PictureSite.ImageLimit, download.Limit);
    }

    [Fact]
    public async Task APictureOfExactlyTheLimitIsAccepted()
    {
        var download = await Downloader().DownloadAsync(_site.Url("/pictures/at-limit.png"), Ct);

        Assert.Equal(PictureSite.ImageLimit, download.Image!.Bytes.Length);
    }

    [Theory]
    [InlineData("http://127.0.0.1:{0}/secret.png")]
    [InlineData("http://[::1]:{0}/secret.png")]
    [InlineData("http://169.254.169.254:{0}/latest/meta-data/")]
    [InlineData("http://intranet.test:{0}/secret.png")]
    [InlineData("http://metadata.test:{0}/latest/meta-data/")]
    [InlineData("ftp://pictures.test:{0}/pictures/cat.png")]
    [InlineData("http://user:secret@pictures.test:{0}/pictures/cat.png")]
    public async Task ALinkToAnInternalAddressIsBlockedWithoutAnyConnection(string pattern)
    {
        var url = new Uri(string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, _site.Port));

        var download = await Downloader().DownloadAsync(url, Ct);

        Assert.Equal(RemoteImageFailure.Blocked, download.Failure);
        Assert.Equal(0, _site.Hits);
    }

    [Theory]
    [InlineData("/to-metadata")]
    [InlineData("/to-intranet")]
    [InlineData("/to-loopback")]
    [InlineData("/to-localhost-v6")]
    public async Task ARedirectToAnInternalAddressIsBlocked(string path)
    {
        var download = await Downloader().DownloadAsync(_site.Url(path), Ct);

        Assert.Equal(RemoteImageFailure.Blocked, download.Failure);
        Assert.False(_site.WasHit("/secret.png"));
    }

    [Fact]
    public async Task AnErrorStatusIsAFailure()
    {
        var download = await Downloader().DownloadAsync(_site.Url("/pictures/missing.png"), Ct);

        Assert.Equal(RemoteImageFailure.Failed, download.Failure);
    }

    [Fact]
    public async Task WithTheRealRuleEvenTheLocalSiteIsOutOfReach()
    {
        // pictures.test resolves to 127.0.0.1: the production connector refuses it.
        var download = await Downloader(new SafeConnector(_site.Resolver)).DownloadAsync(_site.Url("/pictures/cat.png"), Ct);

        Assert.Equal(RemoteImageFailure.Blocked, download.Failure);
        Assert.Equal(0, _site.Hits);
    }

    private RemoteImageDownloader Downloader(SafeConnector? connector = null)
    {
        var client = new HttpClient(SafeHttp.CreateHandler(connector ?? _site.Connector));
        var limits = MediaLimits.Default with { Image = PictureSite.ImageLimit };
        return new RemoteImageDownloader(
            client, _site.Links, UrlImportSettings.Default, limits, NullLogger<RemoteImageDownloader>.Instance);
    }
}
