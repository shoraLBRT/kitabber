using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Platform.Testing.Observability;

/// <summary>
/// Writes what a test host logs as an error, with the exception and its stack, to a file of the test process (#363): a
/// test sees only the <c>500</c>, never the reason. The directory is <see cref="DirectoryVariable"/>, set by
/// <c>scripts/verify.ps1</c>, which keeps the files only when the tests failed; without it nothing is written. Each
/// entry names the test class whose host logged it: classes run in parallel.
/// </summary>
public sealed class ServerErrorLog(string? directory, string source, TimeProvider clock) : ILoggerProvider
{
    /// <summary>The environment variable with the directory of the files.</summary>
    public const string DirectoryVariable = "TEST_SERVER_ERRORS_DIR";

    // One file for all the hosts of the process.
    private static readonly Lock _writing = new();

    /// <summary>The log of a host built now, by the test class that is running.</summary>
    public static ServerErrorLog ForCurrentTest() => new(
        Environment.GetEnvironmentVariable(DirectoryVariable),
        TestContext.Current.TestClass?.TestClassName ?? "outside a test class",
        // The real time, to compare with the times in the TRX: the clock of the host is a fake one.
        TimeProvider.System);

    /// <summary>The file of this process in <paramref name="directory"/>.</summary>
    public static string FileIn(string directory) => Path.Combine(directory, string.Create(
        CultureInfo.InvariantCulture,
        $"{Assembly.GetEntryAssembly()?.GetName().Name ?? "tests"}-{Environment.ProcessId}.log"));

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A log that cannot be written must not fail the test.")]
    private void Write(string category, string message, Exception? exception)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var entry = new StringBuilder()
            .Append(clock.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture))
            .Append(" [").Append(source).Append("] ").Append(category).Append(": ").AppendLine(message);
        if (exception is not null)
        {
            entry.AppendLine(exception.ToString());
        }

        try
        {
            lock (_writing)
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(FileIn(directory), entry.AppendLine().ToString());
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"The server error log was not written: {e.Message}");
        }
    }

    private sealed class Logger(ServerErrorLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is LogLevel.Error or LogLevel.Critical;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (IsEnabled(logLevel))
            {
                log.Write(category, formatter(state, exception), exception);
            }
        }
    }
}
