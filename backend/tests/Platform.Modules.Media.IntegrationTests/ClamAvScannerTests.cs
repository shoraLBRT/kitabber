using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Platform.Modules.Media.Scanning;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-12 (ADR-0182): <see cref="ClamAvScanner"/> speaks clamd's <c>INSTREAM</c> protocol — checked against a local
/// stand-in that reads the chunks as clamd does and answers like it — and reads its verdicts.
/// </summary>
public sealed class ClamAvScannerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACleanFileIsClean()
    {
        await using var clamd = FakeClamd.Start();

        var verdict = await Scanner(clamd).ScanAsync(new MemoryStream(SampleFiles.Pdf(200_000)), Ct);

        Assert.False(verdict.IsInfected);
        Assert.Equal(200_000, clamd.Received.Length);
        Assert.Equal("zINSTREAM", clamd.Command);
    }

    [Fact]
    public async Task TheEicarTestFileIsFoundWithItsName()
    {
        await using var clamd = FakeClamd.Start();

        var verdict = await Scanner(clamd).ScanAsync(new MemoryStream(FakeMalwareScanner.Eicar), Ct);

        Assert.Equal("Eicar-Test-Signature", verdict.Threat);
        Assert.Equal(FakeMalwareScanner.Eicar, clamd.Received);
    }

    [Fact]
    public async Task AnErrorOfClamdThrowsSoTheFileIsCheckedAgain()
    {
        await using var clamd = FakeClamd.Start("INSTREAM size limit exceeded. ERROR");

        await Assert.ThrowsAsync<IOException>(() => Scanner(clamd).ScanAsync(new MemoryStream(SampleFiles.Pdf()), Ct));
    }

    [Fact]
    public async Task AClamdThatDoesNotListenThrows()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        await Assert.ThrowsAnyAsync<SocketException>(() =>
            new ClamAvScanner(new ClamAvOptions("127.0.0.1", port, TimeSpan.FromSeconds(5))).ScanAsync(new MemoryStream([1]), Ct));
    }

    [Theory]
    [InlineData("stream: OK\0", null)]
    [InlineData("stream: Win.Test.EICAR_HDB-1 FOUND\0", "Win.Test.EICAR_HDB-1")]
    [InlineData("stream: Eicar-Signature FOUND\n", "Eicar-Signature")]
    public void TheVerdictIsReadFromTheAnswer(string reply, string? threat) =>
        Assert.Equal(threat, ClamAvScanner.ParseReply(reply).Threat);

    [Theory]
    [InlineData("")]
    [InlineData("stream: FOUND")]
    [InlineData("UNKNOWN COMMAND")]
    [InlineData("stream: Can't allocate memory ERROR")]
    public void AnythingElseThrows(string reply) =>
        Assert.Throws<IOException>(() => ClamAvScanner.ParseReply(reply));

    private static ClamAvScanner Scanner(FakeClamd clamd) =>
        new(new ClamAvOptions("127.0.0.1", clamd.Port, TimeSpan.FromSeconds(10)));

    // One connection like clamd: the NUL-ended command, chunks after their big-endian length until an empty one, then
    // the answer — the given one, or what clamd says of the EICAR test file and of anything else.
    private sealed class FakeClamd : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _serving;

        private FakeClamd(string? reply)
        {
            _listener.Start();
            _serving = ServeAsync(reply);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public string Command { get; private set; } = string.Empty;

        public byte[] Received { get; private set; } = [];

        public static FakeClamd Start(string? reply = null) => new(reply);

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try
            {
                await _serving;
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            _listener.Dispose();
        }

        private async Task ServeAsync(string? reply)
        {
            using var client = await _listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var command = new List<byte>();
            var one = new byte[1];
            while (await stream.ReadAsync(one) == 1 && one[0] != 0)
            {
                command.Add(one[0]);
            }

            Command = Encoding.ASCII.GetString([.. command]);
            using var received = new MemoryStream();
            var length = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(length);
                var size = BinaryPrimitives.ReadInt32BigEndian(length);
                if (size == 0)
                {
                    break;
                }

                var chunk = new byte[size];
                await stream.ReadExactlyAsync(chunk);
                received.Write(chunk);
            }

            Received = received.ToArray();
            var answer = reply
                ?? (Received.AsSpan().IndexOf(FakeMalwareScanner.Eicar) >= 0 ? "stream: Eicar-Test-Signature FOUND" : "stream: OK");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer + "\0"));
        }
    }
}
