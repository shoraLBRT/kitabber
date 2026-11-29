using System.Collections.Concurrent;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// The fetcher of tests (<c>Media:LinkPreview:Fetcher=Fake</c>, ADR-0138): it never touches the network. A link set
/// with <see cref="Set"/> or <see cref="Fail"/> answers that; any other link gets a card titled with its host. It
/// counts the readings, so a test sees what the cache saved.
/// </summary>
public sealed class FakeLinkPreviewFetcher : ILinkPreviewFetcher
{
    private readonly ConcurrentDictionary<string, LinkPreviewFetch> _answers = new(StringComparer.Ordinal);
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public void Set(LinkPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        _answers[preview.Url] = LinkPreviewFetch.Of(preview);
    }

    public void Fail(Uri url, LinkPreviewFailure failure = LinkPreviewFailure.Failed)
    {
        ArgumentNullException.ThrowIfNull(url);
        _answers[url.AbsoluteUri] = LinkPreviewFetch.Failed(failure);
    }

    public void Clear()
    {
        _answers.Clear();
        Interlocked.Exchange(ref _calls, 0);
    }

    public Task<LinkPreviewFetch> FetchAsync(Uri url, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        Interlocked.Increment(ref _calls);
        return Task.FromResult(_answers.TryGetValue(url.AbsoluteUri, out var answer)
            ? answer
            : LinkPreviewFetch.Of(new LinkPreview(url.AbsoluteUri, url.IdnHost, url.IdnHost, null, null, null, null, null, null)));
    }
}
