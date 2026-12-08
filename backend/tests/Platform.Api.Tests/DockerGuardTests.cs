using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Docker.DotNet;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Platform.Testing.Containers;

namespace Platform.Api.Tests;

/// <summary>
/// The container fixtures end in bounded time when Docker hangs (issue #333). The half-alive daemon is a local port that
/// accepts connections and never answers; the real Docker is not touched.
/// </summary>
public sealed class DockerGuardTests : IDisposable
{
    private static readonly DockerTimeouts _short = new(
        Answer: TimeSpan.FromSeconds(1),
        Recheck: TimeSpan.FromMilliseconds(100),
        Start: TimeSpan.FromMinutes(5),
        Stop: TimeSpan.FromSeconds(1));

    /// <summary>Far above the short timeouts, far below "forever".</summary>
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private readonly SilentDocker _docker = new();

    public void Dispose() => _docker.Dispose();

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public async Task SilentDaemonFailsTheFixtureLocallyAndInCi(string? ci)
    {
        var fixture = new SampleFixture(new DockerGuard(_docker.AskAsync, _short), _docker.Endpoint, ci);

        var failure = await Assert.ThrowsAsync<DockerNotRespondingException>(() => InitializeAsync(fixture));

        Assert.Contains("Docker is not responding: the daemon did not answer in 1 s", failure.Message, StringComparison.Ordinal);
        Assert.False(fixture.Built);
        await fixture.DisposeAsync().AsTask().WaitAsync(_bound, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DaemonThatBlocksItsCallerIsBoundedToo()
    {
        using var release = new ManualResetEventSlim();
        var guard = new DockerGuard(
            _ =>
            {
                release.Wait(CancellationToken.None);
                return Task.CompletedTask;
            },
            _short);

        await Assert.ThrowsAsync<DockerNotRespondingException>(() => WithinAsync(guard.EnsureAnswersAsync()));
        release.Set();
    }

    [Fact]
    public async Task OnlyTheFirstFixtureWaitsForADeadDaemon()
    {
        var asked = 0;
        var guard = new DockerGuard(
            token =>
            {
                Interlocked.Increment(ref asked);
                return _docker.AskAsync(token);
            },
            _short);

        for (var i = 0; i < 20; i++)
        {
            await Assert.ThrowsAsync<DockerNotRespondingException>(
                () => InitializeAsync(new SampleFixture(guard, _docker.Endpoint)));
        }

        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task DaemonThatDiesWhileAContainerStartsFailsTheFixture()
    {
        // The first question is answered; then both the daemon and the real StartAsync of Testcontainers meet silence.
        var asked = 0;
        var guard = new DockerGuard(
            token => Interlocked.Increment(ref asked) == 1 ? Task.CompletedTask : _docker.AskAsync(token), _short);
        var fixture = new SampleFixture(guard, _docker.Endpoint);

        var failure = await Assert.ThrowsAsync<DockerNotRespondingException>(() => InitializeAsync(fixture));

        Assert.True(fixture.Built);
        Assert.Contains("stopped answering while the container redis:", failure.Message, StringComparison.Ordinal);
        await fixture.DisposeAsync().AsTask().WaitAsync(_bound, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ContainerThatNeverStartsIsBoundedAndRemembered()
    {
        var guard = new DockerGuard(_ => Task.CompletedTask, _short with { Start = TimeSpan.FromSeconds(1) });

        var failure = await Assert.ThrowsAsync<DockerNotRespondingException>(
            () => WithinAsync(guard.StartAsync("sample", _ => new TaskCompletionSource().Task)));
        Assert.Contains("the container sample did not start in 1 s", failure.Message, StringComparison.Ordinal);

        var started = false;
        await Assert.ThrowsAsync<DockerNotRespondingException>(() => guard.StartAsync("next", _ =>
        {
            started = true;
            return Task.CompletedTask;
        }));
        Assert.False(started);
    }

    [Fact]
    public async Task SlowStartIsNotAHangWhileTheDaemonAnswers()
    {
        // Longer than the daemon has for an answer, like the first pull of an image.
        var asked = 0;
        var guard = new DockerGuard(
            _ =>
            {
                Interlocked.Increment(ref asked);
                return Task.CompletedTask;
            },
            _short);

        await WithinAsync(guard.StartAsync("sample", token => Task.Delay(_short.Answer * 2, token)));

        Assert.True(asked > 1);
    }

    [Fact]
    public async Task StopIsBounded()
    {
        var guard = new DockerGuard(_ => Task.CompletedTask, _short);

        Assert.False(await guard.StopAsync(() => new TaskCompletionSource().Task).WaitAsync(_bound, TestContext.Current.CancellationToken));
        Assert.True(await guard.StopAsync(() => Task.CompletedTask));
    }

    [Fact]
    public async Task WithoutDockerTheTestsAreSkippedLocallyAndFailInCi()
    {
        var guard = new DockerGuard(_ => throw new HttpRequestException("refused"), _short);

        var local = new SampleFixture(guard, _docker.Endpoint);
        await InitializeAsync(local);
        Assert.Contains("Docker is not available: refused", local.SkipMessage(), StringComparison.Ordinal);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => InitializeAsync(new SampleFixture(guard, _docker.Endpoint, ci: "true")));
    }

    private static Task InitializeAsync(SampleFixture fixture) => WithinAsync(fixture.InitializeAsync().AsTask());

    private static Task WithinAsync(Task task) => task.WaitAsync(_bound, TestContext.Current.CancellationToken);

    private sealed class SampleFixture(DockerGuard docker, Uri endpoint, string? ci = null) : ContainerFixture<IContainer>
    {
        public bool Built { get; private set; }

        protected override string ImageName => "redis";

        protected override DockerGuard Docker => docker;

        /// <summary>The skip a test would get; caught by hand, because <c>Assert.Throws</c> lets it through.</summary>
        public string SkipMessage()
        {
            try
            {
                return $"not skipped: {Container}";
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }

        protected override string? Setting(string name) => name == "CI" ? ci : null;

        protected override IContainer Build(string image)
        {
            Built = true;
            return new ContainerBuilder(image).WithDockerEndpoint(endpoint).Build();
        }
    }

    /// <summary>A Docker endpoint that accepts every connection and never answers.</summary>
    private sealed class SilentDocker : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentBag<TcpClient> _clients = [];

        public SilentDocker()
        {
            _listener.Start();
            Endpoint = new Uri($"tcp://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            _ = AcceptAsync();
        }

        public Uri Endpoint { get; }

        public async Task AskAsync(CancellationToken cancellationToken)
        {
            using var client = new DockerClientBuilder().WithEndpoint(Endpoint).WithTimeout(Timeout.InfiniteTimeSpan).Build();
            await client.System.PingAsync(cancellationToken);
        }

        public void Dispose()
        {
            _listener.Dispose();
            foreach (var client in _clients)
            {
                client.Dispose();
            }
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _clients.Add(await _listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // The test has ended.
            }
        }
    }
}
