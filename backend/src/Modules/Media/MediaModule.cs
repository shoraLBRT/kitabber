using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Http;
using Platform.Http.Outbound;
using Platform.Http.RateLimiting;
using Platform.Messaging;
using Platform.Modules.Media.Attachments;
using Platform.Modules.Media.Cleanup;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Gifs;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Images;
using Platform.Modules.Media.LinkCards;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Telegram;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.UrlImports;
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
        services.AddScoped<IPrivateImages, PrivateImages>();
        services.AddScoped<IMediaModeration, MediaModeration>();
        services.AddScoped<ITelegramMediaCopies, TelegramMediaCopies>();
        services.AddScoped<ITelegramArchiveFiles, TelegramArchiveFiles>();
        // The audio the platform makes itself, the reading of a post aloud (E17-12, ADR-0272).
        services.AddScoped<IGeneratedAudio, GeneratedAudioFiles>();
        services.AddApiEndpoints<UploadEndpoints>();
        services.AddApiEndpoints<VideoEndpoints>();
        services.AddApiEndpoints<LoopEndpoints>();
        services.AddApiEndpoints<AttachmentEndpoints>();
        AddLinkPreviews(services, configuration);
        AddUrlImports(services, configuration);
        AddGifs(services, configuration);
        return builder;
    }

    /// <summary>
    /// The previews of links (E06-10, ADR-0138): the connector every outgoing reading of a link shares, the fetcher of
    /// <c>Media:LinkPreview:Fetcher</c> — the HTTP client whose every connection goes through <see cref="SafeConnector"/>,
    /// or the fake — the cache over it and the endpoint.
    /// </summary>
    private static void AddLinkPreviews(IServiceCollection services, IConfiguration configuration)
    {
        var settings = LinkPreviewSettings.Read(configuration);
        services.TryAddSingleton(settings);
        services.AddRateLimitPolicy(LinkPreviewSettings.Policy, LinkPreviewSettings.PolicyDefaults);

        // Every outgoing reading of a link connects through this one rule (ADR-0138); a test gives its own.
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        services.TryAddSingleton(sp => new SafeConnector(sp.GetRequiredService<IDnsResolver>()));
        if (LinkPreviewSettings.ReadFetcher(configuration) == LinkPreviewFetcherProvider.Fake)
        {
            services.TryAddSingleton<FakeLinkPreviewFetcher>();
            services.TryAddSingleton<ILinkPreviewFetcher>(sp => sp.GetRequiredService<FakeLinkPreviewFetcher>());
        }
        else
        {
            services.AddHttpClient<ILinkPreviewFetcher, HttpLinkPreviewFetcher>(HttpLinkPreviewFetcher.ClientName, client =>
                {
                    // The fetcher's own timeout covers the redirects; this one only backs it up.
                    client.Timeout = settings.Timeout + TimeSpan.FromSeconds(1);
                    client.MaxResponseContentBufferSize = settings.MaxBytes;
                })
                .ConfigurePrimaryHttpMessageHandler(sp => SafeHttp.CreateHandler(sp.GetRequiredService<SafeConnector>()));
        }

        services.AddScoped<LinkPreviewCache>();
        services.AddApiEndpoints<LinkPreviewEndpoints>();

        // The link cards (E05-13, ADR-0144) over the previews and the upload by link.
        services.AddScoped<ILinkCards, LinkCards.LinkCards>();
        services.AddApiEndpoints<LinkCardEndpoints>();
    }

    /// <summary>
    /// The upload by link (E06-09, ADR-0143): the downloader over the same <see cref="SafeHttp"/> client setup as the
    /// link previews, the import that hands the picture to <see cref="MediaUploads"/>, its contract and endpoint.
    /// </summary>
    private static void AddUrlImports(IServiceCollection services, IConfiguration configuration)
    {
        var settings = UrlImportSettings.Read(configuration);
        services.TryAddSingleton(settings);
        services.AddRateLimitPolicy(UrlImportSettings.Policy, UrlImportSettings.PolicyDefaults);
        services.AddHttpClient<RemoteImageDownloader>(RemoteImageDownloader.ClientName, client =>
            {
                // The downloader's own timeout covers the redirects; this one only backs it up.
                client.Timeout = settings.Timeout + TimeSpan.FromSeconds(1);
            })
            .ConfigurePrimaryHttpMessageHandler(sp => SafeHttp.CreateHandler(sp.GetRequiredService<SafeConnector>()));
        services.AddScoped<MediaImports>();
        services.AddScoped<IMediaImports>(sp => sp.GetRequiredService<MediaImports>());
        services.AddApiEndpoints<UrlImportEndpoints>();
    }

    /// <summary>
    /// The GIF search and favourites (E06-11, ADR-0162): the provider of <c>Media:Gifs:Provider</c> — Tenor over the
    /// <see cref="SafeHttp"/> handler, or the fake — the signed references and the endpoints.
    /// </summary>
    private static void AddGifs(IServiceCollection services, IConfiguration configuration)
    {
        var settings = GifSettings.Read(configuration);
        services.TryAddSingleton(settings);
        services.AddRateLimitPolicy(GifSettings.SearchPolicy, GifSettings.SearchDefaults);
        services.AddRateLimitPolicy(GifSettings.PreviewPolicy, GifSettings.PreviewDefaults);
        if (settings.Provider == GifProviderKind.Fake)
        {
            services.TryAddSingleton<FakeGifProvider>();
            services.TryAddSingleton<IGifProvider>(sp => sp.GetRequiredService<FakeGifProvider>());
        }
        else
        {
            services.AddHttpClient<IGifProvider, TenorGifProvider>(TenorGifProvider.ClientName, client =>
                {
                    // The provider's own timeout covers each call; this one only backs it up.
                    client.Timeout = settings.Timeout + TimeSpan.FromSeconds(1);
                })
                .ConfigurePrimaryHttpMessageHandler(sp => SafeHttp.CreateHandler(sp.GetRequiredService<SafeConnector>()));
        }

        services.TryAddSingleton(sp => new GifRefs(sp.GetRequiredService<GifSettings>(), sp.GetRequiredService<TimeProvider>()));
        services.AddApiEndpoints<GifEndpoints>();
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

        // The copies of Telegram files go into the library through the upload (ADR-0240), inside the module's consumers.
        services.TryAddSingleton(_ => MediaSettings.ReadLimits(configuration));
        services.AddScoped<MediaUploads>();
        services.AddModuleConsumerOutbox<MediaDbContext>();
        services.AddScoped<ITelegramMediaCopies, TelegramMediaCopies>();
        services.AddScoped<ITelegramArchiveFiles, TelegramArchiveFiles>();
        // The audio the platform makes itself, the reading of a post aloud (E17-12, ADR-0272).
        services.AddScoped<IGeneratedAudio, GeneratedAudioFiles>();
        services.TryAddSingleton(_ => MediaSettings.ReadGifVideo(configuration));

        // The GIFs are converted by the same FFmpeg as the videos, or by the fake with the fake transcoder (ADR-0164).
        if (MediaSettings.ReadTranscoder(configuration) == VideoTranscoderProvider.Fake)
        {
            services.TryAddSingleton<FakeVideoTranscoder>();
            services.TryAddSingleton<IVideoTranscoder>(sp => sp.GetRequiredService<FakeVideoTranscoder>());
            services.TryAddSingleton<FakeGifToVideo>();
            services.TryAddSingleton<IGifToVideo>(sp => sp.GetRequiredService<FakeGifToVideo>());
        }
        else
        {
            services.TryAddSingleton(_ => MediaSettings.ReadFfmpeg(configuration));
            services.TryAddSingleton<IVideoTranscoder, FfmpegVideoTranscoder>();
            services.TryAddSingleton<IGifToVideo, FfmpegGifToVideo>();
        }

        // The antivirus of uploads (ADR-0182): clamd over TCP, or the fake that finds only the EICAR test file.
        if (MediaSettings.ReadAntivirus(configuration) == MalwareScannerProvider.Fake)
        {
            services.TryAddSingleton<FakeMalwareScanner>();
            services.TryAddSingleton<IMalwareScanner>(sp => sp.GetRequiredService<FakeMalwareScanner>());
        }
        else
        {
            services.TryAddSingleton(_ => MediaSettings.ReadClamAv(configuration));
            services.TryAddSingleton<IMalwareScanner, ClamAvScanner>();
        }

        // The check of images for explicit content (ADR-0187): off until a real classifier is connected, or the fake.
        var imageCheck = MediaSettings.ReadImageCheck(configuration);
        services.TryAddSingleton(imageCheck);
        if (imageCheck.Provider == ImageClassifierProvider.Fake)
        {
            services.TryAddSingleton<FakeImageClassifier>();
            services.TryAddSingleton<IImageClassifier>(sp => sp.GetRequiredService<FakeImageClassifier>());
        }
        else
        {
            services.TryAddSingleton<IImageClassifier, OffImageClassifier>();
        }

        // The cleanup of unused files (ADR-0193): the modules that name files register their IMediaReferences.
        services.TryAddSingleton(_ => MediaCleanupSettings.Read(configuration));
        services.AddScoped<MediaCleanup>();
        services.AddHostedService<MediaCleanupService>();

        services.AddPlatformRealtimePublisher(configuration);
        return services;
    }

    /// <summary>
    /// The transcoding consumer (ADR-0135) and the erasure of a deleted account's favourite GIFs (ADR-0162), the latter
    /// with the inbox in the module's schema (ADR-0005); the workers publish nothing for the module.
    /// </summary>
    public static IBusRegistrationConfigurator AddMediaConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<TranscodeVideoConsumer, TranscodeVideoConsumerDefinition>();
        bus.AddConsumer<ConvertGifToVideoConsumer, ConvertGifToVideoConsumerDefinition>();
        bus.AddConsumer<ScanMediaFileConsumer>();
        bus.AddConsumer<CheckImageConsumer, CheckImageConsumerDefinition>();
        bus.AddConsumer<MediaAccountDeletedConsumer, MediaAccountDeletedConsumerDefinition>();
        bus.AddConsumer<CopyTelegramMediaConsumer, CopyTelegramMediaConsumerDefinition>();
        bus.AddConsumer<TelegramFileCopiedConsumer, TelegramFileCopiedConsumerDefinition>();
        bus.AddConsumer<TelegramFileNotCopiedConsumer, TelegramFileNotCopiedConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<MediaDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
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
