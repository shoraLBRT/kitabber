using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace Platform.Modules.Media.Scanning;

/// <summary>Where clamd listens and how long one check may take (ADR-0182).</summary>
/// <param name="Host">The host of clamd, <c>clamav</c> in the stand's compose.</param>
/// <param name="Port">Its TCP port, 3310 by default.</param>
/// <param name="Timeout">The longest check, connection included.</param>
public sealed record ClamAvOptions(string Host, int Port, TimeSpan Timeout)
{
    public const int DefaultPort = 3310;
    public const int DefaultTimeoutSeconds = 120;
}

/// <summary>
/// ClamAV's daemon over TCP (E06-12, ADR-0182): the file goes in the <c>INSTREAM</c> command as chunks, each after its
/// length in four big-endian bytes, ended by an empty one; clamd answers <c>stream: OK</c> or
/// <c>stream: &lt;name&gt; FOUND</c>. Any other answer (an error, a size over clamd's <c>StreamMaxLength</c>) and a
/// connection that fails or takes longer than the timeout throw, so the file is checked again.
/// </summary>
public sealed class ClamAvScanner(ClamAvOptions options) : IMalwareScanner
{
    private const int _chunkSize = 64 * 1024;
    private const string _found = " FOUND";
    private const string _prefix = "stream: ";

    public async Task<ScanVerdict> ScanAsync(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);
        var ct = timeout.Token;
        using var client = new TcpClient();
        await client.ConnectAsync(options.Host, options.Port, ct);
        await using var stream = client.GetStream();
        await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), ct);
        var buffer = ArrayPool<byte>.Shared.Rent(_chunkSize + 4);
        try
        {
            int read;
            while ((read = await content.ReadAsync(buffer.AsMemory(4, _chunkSize), ct)) > 0)
            {
                BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)read);
                await stream.WriteAsync(buffer.AsMemory(0, read + 4), ct);
            }

            BinaryPrimitives.WriteUInt32BigEndian(buffer, 0);
            await stream.WriteAsync(buffer.AsMemory(0, 4), ct);
            await stream.FlushAsync(ct);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return ParseReply(await ReadReplyAsync(stream, ct));
    }

    /// <summary>The verdict in clamd's answer to <c>INSTREAM</c>; an error or an unknown answer throws.</summary>
    public static ScanVerdict ParseReply(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var text = reply.TrimEnd('\0', '\n', '\r', ' ');
        if (text.StartsWith(_prefix, StringComparison.Ordinal))
        {
            var result = text[_prefix.Length..];
            if (result == "OK")
            {
                return ScanVerdict.Clean;
            }

            if (result.EndsWith(_found, StringComparison.Ordinal) && result.Length > _found.Length)
            {
                return ScanVerdict.Infected(result[..^_found.Length]);
            }
        }

        throw new IOException($"ClamAV did not check the file: '{text}'.");
    }

    // The answer ends with the NUL the z-prefixed command asks for, or with the closed connection.
    private static async Task<string> ReadReplyAsync(NetworkStream stream, CancellationToken ct)
    {
        var reply = new List<byte>();
        var buffer = new byte[256];
        while (reply.Count < 4096)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
            {
                break;
            }

            reply.AddRange(buffer.AsSpan(0, read));
            if (buffer[read - 1] == 0)
            {
                break;
            }
        }

        return Encoding.ASCII.GetString([.. reply]);
    }
}
