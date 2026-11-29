using Microsoft.Extensions.DependencyInjection;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Research;
using PersonalVidIQ.Application.Services;

namespace PersonalVidIQ.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddPersonalVidIQApplication(this IServiceCollection services)
    {
        services.AddTransient<ChannelVideoLoader>();
        services.AddTransient<IVideoAnalysisService, VideoAnalysisService>();
        services.AddTransient<IChannelResearchService, ChannelResearchService>();
        services.AddTransient<IResearchService, ResearchService>();
        services.AddTransient<ITrackingService, TrackingService>();
        services.AddTransient<ICollectionService, CollectionService>();
        services.AddTransient<ResearchDataLoader>();
        services.AddTransient<IKeywordResearchService, KeywordResearchService>();
        services.AddTransient<ITrendResearchService, TrendResearchService>();
        services.AddTransient<ITranscriptService, TranscriptService>();
        services.AddTransient<IWatchService, WatchService>();
        services.AddTransient<ICommentService, CommentService>();
        services.AddTransient<IChangeHistoryService, ChangeHistoryService>();
        services.AddTransient<IEarningsService, EarningsService>();
        services.AddTransient<ISimilarChannelService, SimilarChannelService>();
        services.AddSingleton<AccessTokenCache>(); // access tokens live for the process, so the cache must too
        services.AddTransient<IOwnChannelAuth, OwnChannelAuth>();
        services.AddTransient<IMyChannelService, MyChannelService>();
        services.AddTransient<IStudioImportService>(sp => new StudioImportService(
            sp.GetRequiredService<IOwnChannelAuth>(), sp.GetRequiredService<IOwnChannelDataClient>(), sp.GetRequiredService<Media.IStudioExportReader>(),
            sp.GetRequiredService<IStudioImportStore>(), sp.GetRequiredService<TimeProvider>()));
        services.AddTransient<TrackedListSync>();
        return services;
    }
}
