using System.Text.RegularExpressions;
using DotNet.Testcontainers.Containers;

namespace Platform.Testing.Containers;

/// <summary>
/// One container per test assembly, from the same image as the compose.yaml service; a test project declares it with
/// <c>[assembly: AssemblyFixture(typeof(PostgresFixture))]</c> and every test class shares it (ADR-0008). Without
/// Docker the tests that need it are skipped locally (or with VERIFY_SKIP_DOCKER=1); in CI they fail instead. A Docker
/// that hangs fails them everywhere, in bounded time (<see cref="DockerGuard"/>, issue #333).
/// </summary>
public abstract class ContainerFixture<TContainer> : IAsyncLifetime
    where TContainer : class, IContainer
{
    private TContainer? _container;
    private string? _skipReason;

    private bool InCi => !string.IsNullOrEmpty(Setting("CI"));

    /// <summary>The Docker the container runs on; a test of the fixture itself gives a fake one.</summary>
    protected virtual DockerGuard Docker => DockerGuard.Shared;

    /// <summary>The image name in compose.yaml without the tag, for example <c>rabbitmq</c>.</summary>
    protected abstract string ImageName { get; }

    /// <summary>The running container; skips the current test when Docker is not available.</summary>
    protected TContainer Container
    {
        get
        {
            Assert.SkipWhen(_skipReason is not null, _skipReason ?? string.Empty);
            return _container!;
        }
    }

    public async ValueTask InitializeAsync()
    {
        if (Setting("VERIFY_SKIP_DOCKER") == "1" && !InCi)
        {
            _skipReason = "VERIFY_SKIP_DOCKER=1";
            return;
        }

        var image = ComposeImage(ImageName);
        try
        {
            await Docker.EnsureAnswersAsync();
            _container = Build(image);
            await Docker.StartAsync(image, _container.StartAsync);
        }
        catch (Exception e) when (!InCi && e is not DockerNotRespondingException)
        {
            _skipReason = $"Docker is not available: {e.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null && !await Docker.StopAsync(() => _container.DisposeAsync().AsTask()))
        {
            TestContext.Current.SendDiagnosticMessage($"Docker did not remove the {ImageName} container in time");
        }

        GC.SuppressFinalize(this);
    }

    protected abstract TContainer Build(string image);

    /// <summary>An environment variable of the test run (CI, VERIFY_SKIP_DOCKER).</summary>
    protected virtual string? Setting(string name) => Environment.GetEnvironmentVariable(name);

    /// <summary>The image <paramref name="name"/> with the tag compose.yaml gives it, for a fixture that starts more than one container.</summary>
    protected static string ComposeImage(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "compose.yaml")))
        {
            dir = dir.Parent;
        }

        var compose = dir is null ? string.Empty : File.ReadAllText(Path.Combine(dir.FullName, "compose.yaml"));
        var match = Regex.Match(compose, $@"image:\s*({Regex.Escape(name)}:\S+)");
        return match.Success
            ? match.Groups[1].Value
            : throw new InvalidOperationException($"compose.yaml with a {name} image was not found above the test binaries");
    }
}
