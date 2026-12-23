using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Platform.Testing.Containers;

/// <summary>
/// Reads the letters Mailpit caught (its API, https://mailpit.axllent.org/docs/api-v1/). Tests share one Mailpit,
/// so each test sends to an address of its own and waits for the letter there. Letters are sent in parallel, so their
/// order at Mailpit is not the order they were asked for: an address that gets several kinds of letters is read by
/// subject.
/// </summary>
/// <param name="baseAddress">The address of the Mailpit API.</param>
/// <param name="handler">Answers instead of the network, for the tests of this client.</param>
public sealed class MailpitClient(Uri baseAddress, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler()) { BaseAddress = baseAddress };

    /// <summary>The letters to <paramref name="recipient"/>, the last to arrive first, without their bodies.</summary>
    public async Task<IReadOnlyList<MailpitSummary>> SearchAsync(string recipient, CancellationToken cancellationToken = default)
    {
        var query = Uri.EscapeDataString($"to:\"{recipient}\"");
        var result = await _http.GetFromJsonAsync<MailpitSearch>($"api/v1/search?query={query}", cancellationToken);
        return result?.Messages ?? [];
    }

    /// <summary>A whole letter by its Mailpit id.</summary>
    public async Task<MailpitMessage> GetAsync(string id, CancellationToken cancellationToken = default) =>
        await _http.GetFromJsonAsync<MailpitMessage>($"api/v1/message/{Uri.EscapeDataString(id)}", cancellationToken)
        ?? throw new InvalidOperationException($"Mailpit has no message {id}");

    /// <summary>The headers of a letter by its Mailpit id, as they came.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> HeadersAsync(
        string id, CancellationToken cancellationToken = default) =>
        await _http.GetFromJsonAsync<Dictionary<string, IReadOnlyList<string>>>(
            $"api/v1/message/{Uri.EscapeDataString(id)}/headers", cancellationToken)
        ?? throw new InvalidOperationException($"Mailpit has no message {id}");

    /// <summary>Waits until a letter to <paramref name="recipient"/> arrives and returns it; fails after <paramref name="timeout"/>.</summary>
    public Task<MailpitMessage> WaitForAsync(string recipient, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        WaitForAsync(recipient, string.Empty, 1, timeout, cancellationToken);

    /// <summary>
    /// Waits until <paramref name="count"/> letters to <paramref name="recipient"/> whose subject starts with
    /// <paramref name="subject"/> have arrived and returns the last of them; fails after <paramref name="timeout"/>.
    /// Letters of one kind have no other order than their arrival: read each before the next is asked for.
    /// </summary>
    public async Task<MailpitMessage> WaitForAsync(
        string recipient, string subject, int count, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        while (true)
        {
            var letters = await SearchAsync(recipient, cancellationToken);
            var found = letters.Where(l => l.Subject.StartsWith(subject, StringComparison.Ordinal)).ToList();
            if (found.Count >= count)
            {
                return await GetAsync(found[0].Id, cancellationToken);
            }

            if (cts.IsCancellationRequested)
            {
                Assert.Fail(
                    $"letter {count} \"{subject}\" to {recipient} did not reach Mailpit in {timeout.TotalSeconds:0}s; "
                    + $"arrived: {string.Join(", ", letters.Select(l => $"\"{l.Subject}\""))}");
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    public void Dispose() => _http.Dispose();

    private sealed record MailpitSearch([property: JsonPropertyName("messages")] IReadOnlyList<MailpitSummary> Messages);
}

public sealed record MailpitAddress(
    [property: JsonPropertyName("Name")] string Name,
    [property: JsonPropertyName("Address")] string Address);

public sealed record MailpitSummary(
    [property: JsonPropertyName("ID")] string Id,
    [property: JsonPropertyName("Subject")] string Subject);

public sealed record MailpitMessage(
    [property: JsonPropertyName("ID")] string Id,
    [property: JsonPropertyName("MessageID")] string MessageId,
    [property: JsonPropertyName("From")] MailpitAddress From,
    [property: JsonPropertyName("To")] IReadOnlyList<MailpitAddress> To,
    [property: JsonPropertyName("Subject")] string Subject,
    [property: JsonPropertyName("Text")] string Text,
    [property: JsonPropertyName("HTML")] string Html);
