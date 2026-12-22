using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Testing.Api;
using Platform.Testing.Observability;

namespace Platform.Api.Tests;

/// <summary>
/// #363: the errors of a test host, with the exception and its stack, reach the file CI uploads after a failed run.
/// </summary>
public sealed class ServerErrorLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"server-errors-{Guid.NewGuid():N}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task ExceptionBehindA500IsWrittenWithItsStackAndTheTestClass()
    {
        var directory = ProcessDirectory();
        using var api = new PlatformApiFactory().WithModule(TestModule.Register);

        using var response = await api.CreateClient().GetAsync(new Uri("/api/v1/test/crash", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        // Another class calls the same address: its entry has its own name.
        var entry = Assert.Single(EntriesOf(directory), e => e.Contains("/api/v1/test/crash", StringComparison.Ordinal)
            && e.Contains($"[{typeof(ServerErrorLogTests).FullName}]", StringComparison.Ordinal));
        Assert.Contains("System.InvalidOperationException: secret internals", entry, StringComparison.Ordinal);
        Assert.Contains($"at {typeof(TestModule).FullName}", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void HostATestBuildsItselfIsCoveredToo()
    {
        var directory = ProcessDirectory();
        using var host = Host.CreateApplicationBuilder().Build();
        var marker = Guid.NewGuid().ToString("N");

        Log(host.Services.GetRequiredService<ILogger<ServerErrorLogTests>>(), LogLevel.Error, marker);

        Assert.Single(EntriesOf(directory), e => e.Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyErrorsAreWrittenAndOnlyWithADirectory()
    {
        using var log = new ServerErrorLog(_directory, "Sample", TimeProvider.System);
        using var off = new ServerErrorLog(null, "Sample", TimeProvider.System);

        Log(log.CreateLogger("Category"), LogLevel.Warning, "A warning");
        Log(off.CreateLogger("Category"), LogLevel.Error, "Nowhere to write");
        Assert.False(Directory.Exists(_directory));

        Log(log.CreateLogger("Category"), LogLevel.Critical, "Out of memory");
        Assert.EndsWith("[Sample] Category: Out of memory", Assert.Single(EntriesOf(_directory)), StringComparison.Ordinal);
    }

    private static void Log(ILogger logger, LogLevel level, string message) =>
        logger.Log(level, default, message, null, (text, _) => text);

    /// <summary>The directory of the running test process; a run outside <c>verify.ps1</c> has none and gets one here.</summary>
    private string ProcessDirectory()
    {
        if (Environment.GetEnvironmentVariable(ServerErrorLog.DirectoryVariable) is { Length: > 0 } set)
        {
            return set;
        }

        Environment.SetEnvironmentVariable(ServerErrorLog.DirectoryVariable, _directory);
        return _directory;
    }

    private static string[] EntriesOf(string directory)
    {
        // Hosts of other test classes may be writing.
        using var file = new FileStream(ServerErrorLog.FileIn(directory), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd().Split(Environment.NewLine + Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }
}
