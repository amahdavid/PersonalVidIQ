using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Infrastructure.Media;
using PersonalVidIQ.Infrastructure.OAuth;
using PersonalVidIQ.Infrastructure.Persistence;
using PersonalVidIQ.Infrastructure.Status;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Infrastructure.YouTube;

namespace PersonalVidIQ.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddPersonalVidIQInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<YouTubeOptions>()
            .Bind(configuration.GetSection(YouTubeOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DataCollectionOptions>()
            .Bind(configuration.GetSection(DataCollectionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<MediaOptions>()
            .Bind(configuration.GetSection(MediaOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<CommentOptions>()
            .Bind(configuration.GetSection(CommentOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<EarningsOptions>()
            .Bind(configuration.GetSection(EarningsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<YouTubeOAuthOptions>()
            .Bind(configuration.GetSection(YouTubeOAuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IMediaToolRunner, YtDlpMediaRunner>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDatabaseProbe, NpgsqlDatabaseProbe>();
        services.AddSingleton<ISystemStatusService, SystemStatusService>();

        services.AddPooledDbContextFactory<PersonalVidIQDbContext>((sp, options) =>
            DbContextConfiguration.Configure(options, sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));
        services.AddSingleton<IDatabaseMigrator, DatabaseMigrator>();
        services.AddSingleton<IStorageProbe, StorageProbe>();
        services.AddSingleton<IChannelStore, ChannelStore>();
        services.AddSingleton<IVideoStore, VideoStore>();
        services.AddSingleton<IStudioImportStore, StudioImportStore>();
        services.AddSingleton<IStudioExportReader, StudioExportReader>();
        services.AddSingleton<ISnapshotStore, SnapshotStore>();
        services.AddSingleton<IRetentionService, RetentionService>();
        services.AddSingleton<IQuotaLedger, PostgresQuotaLedger>();
        services.AddSingleton<ISearchCache, PostgresSearchCache>();
        services.AddSingleton<ITranscriptStore, TranscriptStore>();
        services.AddSingleton<ICollectionStateStore, CollectionStateStore>();
        services.AddSingleton<ICollectionRunLog, CollectionRunLog>();
        services.AddSingleton<IResearchDataStore, ResearchDataStore>();
        services.AddSingleton<IConnectedChannelStore, ConnectedChannelStore>();
        services.AddSingleton<IRefreshTokenStore, KeychainRefreshTokenStore>();
        services.AddSingleton<ILoopbackListener, LoopbackListener>();
        services.AddSingleton<IBrowserLauncher, BrowserLauncher>();

        services.AddOptions<ResearchOptions>()
            .Bind(configuration.GetSection(ResearchOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHttpClient<IYouTubeDataClient, YouTubeDataClient>((sp, client) =>
        {
            var yt = sp.GetRequiredService<IOptions<YouTubeOptions>>().Value;
            client.BaseAddress = new Uri(yt.BaseUrl.EndsWith('/') ? yt.BaseUrl : yt.BaseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(yt.RequestTimeoutSeconds);
        });

        services.AddHttpClient<IOwnChannelDataClient, OwnChannelDataClient>((sp, client) =>
        {
            var yt = sp.GetRequiredService<IOptions<YouTubeOptions>>().Value;
            client.BaseAddress = new Uri(yt.BaseUrl.EndsWith('/') ? yt.BaseUrl : yt.BaseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(yt.RequestTimeoutSeconds);
        });

        services.AddHttpClient<IYouTubeAnalyticsClient, YouTubeAnalyticsClient>((sp, client) =>
        {
            var yt = sp.GetRequiredService<IOptions<YouTubeOptions>>().Value;
            client.BaseAddress = new Uri(yt.AnalyticsBaseUrl.EndsWith('/') ? yt.AnalyticsBaseUrl : yt.AnalyticsBaseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(yt.RequestTimeoutSeconds);
        });

        services.AddHttpClient<IThumbnailFetcher, ThumbnailFetcher>(client => client.Timeout = TimeSpan.FromSeconds(ThumbnailFetcher.TimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        services.AddHttpClient<IOAuthTokenClient, OAuthTokenClient>(client => client.Timeout = TimeSpan.FromSeconds(OAuthTokenClient.TimeoutSeconds));

        return services;
    }
}
