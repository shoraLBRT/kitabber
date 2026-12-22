using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Platform.Testing.Observability;

/// <summary>
/// Gives every host built in the test process a <see cref="ServerErrorLog"/> (#363): the Api of
/// <c>PlatformApiFactory</c> and the workers a test builds itself alike. .NET announces each built host on the
/// <c>Microsoft.Extensions.Hosting</c> diagnostic listener, the one <c>WebApplicationFactory</c> finds the Api by.
/// </summary>
internal static class ServerErrorCapture
{
    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255:The 'ModuleInitializer' attribute should not be used in libraries",
        Justification = "The library is only used by tests, and no test should have to ask for the log.")]
    internal static void Start() => DiagnosticListener.AllListeners.Subscribe(new Listeners());

    private abstract class Observer<T> : IObserver<T>
    {
        public abstract void OnNext(T value);

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    private sealed class Listeners : Observer<DiagnosticListener>
    {
        public override void OnNext(DiagnosticListener value)
        {
            if (value.Name == "Microsoft.Extensions.Hosting")
            {
                value.Subscribe(new Hosts());
            }
        }
    }

    private sealed class Hosts : Observer<KeyValuePair<string, object?>>
    {
        public override void OnNext(KeyValuePair<string, object?> value)
        {
            // The logger factory of the host owns the log from here; loggers it has already given out get it too.
            if (value is { Key: "HostBuilt", Value: IHost host })
            {
                host.Services.GetService<ILoggerFactory>()?.AddProvider(ServerErrorLog.ForCurrentTest());
            }
        }
    }
}
