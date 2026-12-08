using System.Diagnostics;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;

namespace Platform.Testing.Containers;

/// <summary>How long the tests wait for Docker (issue #333).</summary>
/// <param name="Answer">For the daemon to answer a trivial question. A healthy one needs well under a second.</param>
/// <param name="Recheck">How often the daemon is asked again while a container starts.</param>
/// <param name="Start">For one container: the pull of its image, which can take minutes, the start and the readiness check.</param>
/// <param name="Stop">For removing one container.</param>
public sealed record DockerTimeouts(TimeSpan Answer, TimeSpan Recheck, TimeSpan Start, TimeSpan Stop)
{
    /// <summary>
    /// <see cref="Start"/> stays below the hang timeout of <c>scripts/verify-lib.ps1</c> (5 minutes in CI, 15 locally),
    /// so that the message of the fixture comes first.
    /// </summary>
    public static DockerTimeouts Default { get; } = new(
        Answer: TimeSpan.FromSeconds(30),
        Recheck: TimeSpan.FromSeconds(15),
        Start: TimeSpan.FromMinutes(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) ? 10 : 3),
        Stop: TimeSpan.FromMinutes(1));
}

/// <summary>Docker is there but hangs: unlike a machine without Docker, this fails the tests everywhere.</summary>
public sealed class DockerNotRespondingException(string message) : Exception(message);

/// <summary>
/// Bounds every wait of the container fixtures (issue #333): Docker Desktop can accept a connection and never answer,
/// and Testcontainers has no timeouts of its own, not even while it looks for the endpoint. A slow pull is not a dead
/// daemon, so a starting container has minutes as long as the daemon keeps answering. The first hang is remembered:
/// the other fixtures of the process fail at once instead of waiting again.
/// </summary>
/// <param name="ask">A trivial question to the daemon. It may block its thread; an exception means there is no Docker.</param>
public sealed class DockerGuard(Func<CancellationToken, Task> ask, DockerTimeouts timeouts)
{
    private readonly Lock _lock = new();
    private Task? _firstAnswer;
    private volatile string? _hang;

    /// <summary>The Docker of this machine, one verdict per test process.</summary>
    public static DockerGuard Shared { get; } = new(AskDaemonAsync, DockerTimeouts.Default);

    /// <summary>
    /// Returns once the daemon has answered; the first call asks, the others share its result. Call it before anything
    /// of Testcontainers: its builders look for the endpoint synchronously.
    /// </summary>
    public Task EnsureAnswersAsync()
    {
        lock (_lock)
        {
            return _firstAnswer ??= AskAsync();
        }
    }

    /// <summary>Runs <paramref name="start"/> while the daemon keeps answering, at most <see cref="DockerTimeouts.Start"/>.</summary>
    public async Task StartAsync(string name, Func<CancellationToken, Task> start)
    {
        await EnsureAnswersAsync();
        ThrowIfHung();

        var cancellation = new CancellationTokenSource();
        var starting = Task.Run(() => start(cancellation.Token));
        var watch = Stopwatch.StartNew();
        try
        {
            while (!await EndsWithinAsync(starting, Min(timeouts.Recheck, timeouts.Start - watch.Elapsed)))
            {
                if (watch.Elapsed >= timeouts.Start)
                {
                    throw Hung($"the container {name} did not start in {Seconds(timeouts.Start)}, though the daemon answers");
                }

                // An error is an answer too: if it matters, the start itself fails with it.
                var asking = Task.Run(() => ask(cancellation.Token));
                await Task.WhenAny(starting, asking, Task.Delay(timeouts.Answer));
                if (!starting.IsCompleted && !asking.IsCompleted)
                {
                    throw Hung($"the daemon stopped answering while the container {name} was starting");
                }
            }
        }
        finally
        {
            // Not awaited: what hangs may ignore the cancellation.
            _ = cancellation.CancelAsync();
        }

        await starting;
    }

    /// <summary>
    /// Runs <paramref name="stop"/> for at most <see cref="DockerTimeouts.Stop"/>. Giving up does not fail the tests that
    /// have already run: the resource reaper of Testcontainers removes the container after the process has ended.
    /// </summary>
    /// <returns>Whether the container is known to be removed.</returns>
    public async Task<bool> StopAsync(Func<Task> stop)
    {
        if (_hang is not null)
        {
            return false;
        }

        var stopping = Task.Run(stop);
        if (!await EndsWithinAsync(stopping, timeouts.Stop))
        {
            return false;
        }

        await stopping;
        return true;
    }

    private static async Task AskDaemonAsync(CancellationToken cancellationToken)
    {
        // The first access pings every possible endpoint, synchronously and without a timeout.
        var endpoint = TestcontainersSettings.OS?.DockerEndpointAuthConfig;
        if (endpoint is null)
        {
            // No Docker: the builder of the container says so in detail.
            return;
        }

        // Not only a ping: Docker Desktop answers it while its engine hangs.
        using var client = endpoint.GetDockerClientBuilder(ResourceReaper.DefaultSessionId).Build();
        await client.Containers.ListContainersAsync(new ContainersListParameters { Limit = 1 }, cancellationToken);
    }

    private static async Task<bool> EndsWithinAsync(Task task, TimeSpan timeout) =>
        await Task.WhenAny(task, Task.Delay(timeout > TimeSpan.Zero ? timeout : TimeSpan.Zero)) == task;

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static string Seconds(TimeSpan time) => FormattableString.Invariant($"{time.TotalSeconds:0.#} s");

    private async Task AskAsync()
    {
        var cancellation = new CancellationTokenSource();
        var asking = Task.Run(() => ask(cancellation.Token));
        if (!await EndsWithinAsync(asking, timeouts.Answer))
        {
            _ = cancellation.CancelAsync();
            throw Hung($"the daemon did not answer in {Seconds(timeouts.Answer)}");
        }

        await asking;
    }

    private DockerNotRespondingException Hung(string reason)
    {
        _hang ??= $"Docker is not responding: {reason}. Check `docker ps`, restart Docker and run the tests again, "
            + "or set VERIFY_SKIP_DOCKER=1 to skip the container tests locally.";
        return new DockerNotRespondingException(_hang);
    }

    private void ThrowIfHung()
    {
        if (_hang is { } message)
        {
            throw new DockerNotRespondingException(message);
        }
    }
}
