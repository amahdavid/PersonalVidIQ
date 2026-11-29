using System.ComponentModel;
using ModelContextProtocol.Server;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.Interfaces;

namespace PersonalVidIQ.Mcp.Tools;

[McpServerToolType]
public sealed class MyChannelTools(IMyChannelService myChannel, IStudioImportService studio)
{
    [McpServerTool(Name = "get_my_videos", Title = "Get my videos", ReadOnly = true, OpenWorld = true)]
    [Description("Your uploads (including unlisted and private) with lifetime views, watch time, AVD, % viewed and subscribers gained. About 3 quota units + 1 Analytics query. " +
                 "Needs a connected channel (personalvidiq auth). Numbers are YouTube Analytics for your channel; CTR appears only when a Studio export was imported.")]
    public Task<MyVideosReport> GetMyVideos(
        [Description("A connected channel (@handle or UC id). Defaults to your default channel.")] string? channel = null,
        [Description("How many of the newest uploads, 1 to 50. Default 25. Values outside the range are clamped.")] int maxResults = 25,
        [Description("Include unlisted and private videos. Default true.")] bool includePrivate = true,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(() => myChannel.GetMyVideosAsync(channel, maxResults, includePrivate, cancellationToken));

    [McpServerTool(Name = "get_my_channel_analytics", Title = "Get my channel analytics", ReadOnly = true, OpenWorld = true)]
    [Description("Your channel over a period: daily views, watch time, AVD and subscribers, the change from the previous period, top 10 videos and traffic sources. " +
                 "0-1 quota units + about 4 Analytics queries. Needs a connected channel (personalvidiq auth). Numbers are YouTube Analytics for your channel.")]
    public Task<MyChannelReport> GetMyChannelAnalytics(
        [Description("A connected channel (@handle or UC id). Defaults to your default channel.")] string? channel = null,
        [Description("Days in the period, 1 to 365. Default 28. It ends yesterday (Pacific). Values outside the range are clamped.")] int periodDays = 28,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(() => myChannel.GetChannelAnalyticsAsync(channel, periodDays, cancellationToken));

    [McpServerTool(Name = "analyze_my_video", Title = "Analyse my video", ReadOnly = true, OpenWorld = true)]
    [Description("One of your videos in depth: views over time, AVD and % viewed, the retention curve with the hook and biggest drop-offs, traffic sources (packaging vs search) " +
                 "and top search terms, subscribers vs non-subscribers, title and thumbnail changes with real before/after numbers, and CTR from a Studio import if you've imported one. " +
                 "About 1 quota unit + 5 Analytics queries. Needs a connected channel (personalvidiq auth).")]
    public Task<MyVideoAnalysis> AnalyzeMyVideo(
        [Description("Your video's id or URL.")] string video,
        [Description("A connected channel (@handle or UC id). Defaults to your default channel.")] string? channel = null,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(() => myChannel.AnalyzeVideoAsync(video, channel, cancellationToken));

    [McpServerTool(Name = "compare_my_videos", Title = "Compare my videos", ReadOnly = true, OpenWorld = true)]
    [Description("Up to 10 of your videos side by side on packaging and retention: first-7-day views, AVD, % viewed, hook retention, packaging-driven and search share, " +
                 "subscribers gained and imported CTR, ranked on each measure. About 1-3 quota units + 1 Analytics query plus 3 per video. Needs a connected channel (personalvidiq auth).")]
    public Task<MyVideoComparison> CompareMyVideos(
        [Description("1 to 10 of your video ids or URLs. Give this or latest, not both.")] string[]? videos = null,
        [Description("Compare your latest N uploads, 1 to 10. Give this or videos, not both.")] int? latest = null,
        [Description("A connected channel (@handle or UC id). Defaults to your default channel.")] string? channel = null,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(() => myChannel.CompareVideosAsync(videos, latest, channel, cancellationToken));

    [McpServerTool(Name = "import_studio_export", Title = "Import a Studio export", ReadOnly = false, OpenWorld = true)]
    [Description("Load a YouTube Studio export (the ZIP from Analytics → Advanced mode → download → CSV, or its Table data.csv) so thumbnail impressions and CTR join your other numbers. " +
                 "Works with single-video and channel-wide exports. 0-1 quota units (1 only when matching a single-video export by title). Kept until replaced or cleared (clear: true).")]
    public async Task<object> ImportStudioExport(
        [Description("Path to the export ZIP, its unzipped folder, or Table data.csv (inside your home folder, e.g. ~/Downloads/...). Not needed with clear: true.")] string? path = null,
        [Description("A connected channel (@handle or UC id). Defaults to your default channel.")] string? channel = null,
        [Description("For a single-video export: the video's id or URL. Optional when the file name's title matches one of your uploads.")] string? video = null,
        [Description("Range start (yyyy-MM-dd), only needed when the file name has no dates.")] string? startDate = null,
        [Description("Range end (yyyy-MM-dd), only needed when the file name has no dates.")] string? endDate = null,
        [Description("Delete every imported Studio row for the channel instead of importing.")] bool clear = false,
        CancellationToken cancellationToken = default)
    {
        if (clear)
        {
            var removed = await ToolGuard.Run(() => studio.ClearAsync(channel, cancellationToken));
            return new { Cleared = removed };
        }

        return await ToolGuard.Run(() => studio.ImportAsync(path ?? string.Empty, channel, video, ParseDate(startDate, "startDate"), ParseDate(endDate, "endDate"), cancellationToken));
    }

    private static DateOnly? ParseDate(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? null
        : DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d
        : throw new ModelContextProtocol.McpException($"Invalid input: {name} must be yyyy-MM-dd.");
}
