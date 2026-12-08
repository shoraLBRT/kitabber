using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Platform.Caching;
using Platform.Modules.Posts;

namespace Platform.Analytics.IntegrationTests;

/// <summary>
/// Both ends of the analytics events in one container: the side that appends, as in the API, and the delivery, as in the
/// workers, with the buffer in memory and a fake clock. Counts the metrics of the events.
/// </summary>
internal sealed class AnalyticsHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly MeterListener _listener = new();
    private readonly Dictionary<string, long> _metrics = new(StringComparer.Ordinal);

    public AnalyticsHost(IAnalyticsSink? sink = null, params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>
        {
            [CacheServiceCollectionExtensions.ProviderKey] = "InMemory",
            [AnalyticsSettings.ProviderKey] = "InMemory",
        };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection()
            .AddLogging()
            .AddMetrics()
            .AddSingleton<TimeProvider>(Time)
            .AddPlatformCache(configuration)
            .AddAnalyticsEvents(configuration)
            .AddAnalyticsDelivery(configuration)
            .AddSingleton(ViewEvents.Stream);
        if (sink is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(sink));
        }

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var meters = _services.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == AnalyticsMetrics.MeterName && instrument.Meter.Scope == meters)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            _metrics[instrument.Name] = _metrics.GetValueOrDefault(instrument.Name) + value);
        _listener.Start();
    }

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    public IServiceProvider Services => _services;

    public IAnalyticsEvents Events => _services.GetRequiredService<IAnalyticsEvents>();

    public Task<bool> DeliverAsync(CancellationToken ct) =>
        _services.GetRequiredService<AnalyticsDelivery>().DeliverAsync(ct);

    public long Metric(string name) => _metrics.GetValueOrDefault(name);

    public async ValueTask DisposeAsync()
    {
        _listener.Dispose();
        await _services.DisposeAsync();
    }
}

/// <summary>A sink a test breaks and mends: before or after the real insert, as a refused connection or a lost answer.</summary>
internal sealed class FaultySink(IAnalyticsSink inner) : IAnalyticsSink
{
    public bool Down { get; set; }

    public bool LosesAnswers { get; set; }

    public int Calls { get; private set; }

    public async Task InsertAsync(
        AnalyticsStreamDefinition stream, string token, IReadOnlyList<string> rows, CancellationToken cancellationToken)
    {
        Calls++;
        if (Down)
        {
            throw new HttpRequestException("connection refused");
        }

        await inner.InsertAsync(stream, token, rows, cancellationToken);
        if (LosesAnswers)
        {
            throw new TimeoutException("the answer was lost");
        }
    }
}
