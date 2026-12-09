using System.Net;
using System.Net.Http.Headers;

namespace Platform.Telegram.Gateway.Files;

/// <summary>
/// A plain HTTP <c>PUT</c> to the signed address of the storage (ADR-0240): the gateway holds no key of it. The address
/// is a secret for its lifetime, so the client is made here, without traces, and nothing writes it to a log.
/// </summary>
internal sealed class HttpFileUploads : IFileUploads, IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        ActivityHeadersPropagator = null,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    {
        Timeout = TimeSpan.FromMinutes(30),
    };

    public void Dispose() => _http.Dispose();

    public async Task<bool> PutAsync(Uri url, string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using var content = new StreamContent(file);
        content.Headers.ContentLength = file.Length;
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _http.PutAsync(url, content, ct);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            return false;
        }

        // The status only: the answer of the storage may repeat the address.
        return response.IsSuccessStatusCode
            ? true
            : throw new HttpRequestException($"The storage did not take the file: {(int)response.StatusCode}", null, response.StatusCode);
    }
}
