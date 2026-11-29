using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Http;
using Platform.Messaging;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Images;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.Videos;
using Platform.Persistence;
using Platform.Realtime;

namespace Platform.Modules.Media;

/// <summary>
/// The Media module (ADR-0030): in the API host the upload API, its database and the object storage; in the workers
/// host the transcoding of videos (E06-06, ADR-0135).
/// </summary>
public static class MediaModule
{
    /// <summary>The upload API (<see cref="UploadEndpoints"/>), its database and the storage of <c>Media:Storage:Provider</c>.</summary>
    public static WebApplicationBuilder AddMediaModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;
        var services = builder.Services;
        AddDatabaseAndStorage(services, configuration);
        services.TryAddSingleton(MediaSettings.ReadLimits(configuration));

        // Read when first needed, like the storage: the host has already checked the settings at start.
        services.TryAddSingleton(_ => new ImgproxyUrls(MediaSettings.ReadImages(configuration)));
        services.AddScoped<MediaUploads>();
        services.AddScoped<IMediaLibrary, MediaLibrary>();
        services.AddApiEndpoints<UploadEndpoints>();
        services.AddApiEndpoints<VideoEndpoints>();
        return builder;
    }

    /// <summary>
    /// The module's outbox in the API host (ADR-0005): an uploaded video queues <see cref="TranscodeVideo"/> through
    /// <c>IModuleOutbox&lt;MediaDbContext&gt;</c> with its record (ADR-0135).
    /// </summary>
    public static IBusRegistrationConfigurator AddMediaOutbox(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        return bus.AddModuleOutbox<MediaDbContext>();
    }

    /// <summary>
    /// The module in the workers host (ADR-0135): its database, the storage, the transcoder of
    /// <c>Media:Video:Transcoder</c> and the realtime channel the progress goes through; its consumer comes from
    /// <see cref="AddMediaConsumers"/>.
    /// </summary>
    public static IServiceCollection AddMediaWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        AddDatabaseAndStorage(services, configuration);
        services.TryAddSingleton(_ => MediaSettings.ReadVideo(configuration));
        if (MediaSettings.ReadTranscoder(configuration) == VideoTranscoderProvider.Fake)
        {
            services.TryAddSingleton<FakeVideoTranscoder>();
            services.TryAddSingleton<IVideoTranscoder>(sp => sp.GetRequiredService<FakeVideoTranscoder>());
        }
        else
        {
            services.TryAddSingleton(_ => MediaSettings.ReadFfmpeg(configuration));
            services.TryAddSingleton<IVideoTranscoder, FfmpegVideoTranscoder>();
        }

        services.AddPlatformRealtimePublisher(configuration);
        return services;
    }

    /// <summary>The transcoding consumer (ADR-0135). It publishes nothing, so the module needs no outbox here.</summary>
    public static IBusRegistrationConfigurator AddMediaConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<TranscodeVideoConsumer, TranscodeVideoConsumerDefinition>();
        return bus;
    }

    private static void AddDatabaseAndStorage(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<MediaDbContext>(configuration.GetConnectionString(MediaSettings.ConnectionStringName)!);
        if (MediaSettings.ReadProvider(configuration) == StorageProvider.InMemory)
        {
            services.TryAddSingleton<InMemoryObjectStorage>();
            services.TryAddSingleton<IObjectStorage>(sp => sp.GetRequiredService<InMemoryObjectStorage>());
        }
        else
        {
            // Read when first needed: the host has already checked the settings at start (ADR-0007).
            services.TryAddSingleton(_ => MediaSettings.ReadS3(configuration));
            services.TryAddSingleton<IObjectStorage, S3ObjectStorage>();
        }
    }
}
