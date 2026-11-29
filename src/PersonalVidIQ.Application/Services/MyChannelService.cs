using System.Globalization;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// The user's own channel through YouTube Analytics: recent uploads with lifetime numbers, and a channel overview for a
/// period. Analytics are fetched live and never stored; video metadata is saved through the video store so title and
/// thumbnail changes are recorded (without tracking the video).
/// </summary>
public sealed class MyChannelService(
    IOwnChannelAuth auth,
    IOwnChannelDataClient data,
    IYouTubeAnalyticsClient analytics,
    IVideoStore videos,
    IStudioImportStore studioImports,
    IOptions<DataCollectionOptions> options,
    TimeProvider timeProvider) : IMyChannelService
{
    public const string SourceLabel = "YouTube Analytics (your channel)";
    public const int MaxVideos = 50;
    public const int MaxPeriodDays = 365;

    /// <summary>The Analytics API accepts up to 200 video ids in one filter.</summary>
    internal const int FilterBatchSize = 200;

    private static readonly string[] LifetimeMetrics =
        ["views", "estimatedMinutesWatched", "averageViewDuration", "averageViewPercentage", "subscribersGained", "likes", "comments", "shares"];

    private static readonly string[] DailyMetrics = ["views", "estimatedMinutesWatched", "averageViewDuration", "subscribersGained", "subscribersLost"];
    private static readonly string[] TotalsMetrics = ["views", "estimatedMinutesWatched", "subscribersGained", "subscribersLost"];

    public async Task<MyVideosReport> GetMyVideosAsync(string? channel, int maxResults, bool includePrivate, CancellationToken cancellationToken)
    {
        var own = await auth.ResolveAsync(channel, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var notes = new List<string>();

        var max = Math.Clamp(maxResults, 1, MaxVideos);
        if (max != maxResults)
        {
            notes.Add($"maxResults must be 1 to {MaxVideos}; used {max}.");
        }

        var uploads = await data.GetUploadsAsync(own.ChannelId, max, cancellationToken);
        var batch = uploads.Count == 0
            ? new VideoBatch([], [])
            : await data.GetVideosAsync(own.ChannelId, uploads.Select(u => u.VideoId).ToList(), cancellationToken);

        // Newest first, as the uploads playlist lists them.
        var byId = batch.Videos.ToDictionary(v => v.Id);
        var fetched = uploads.Where(u => byId.ContainsKey(u.VideoId)).Select(u => byId[u.VideoId]).ToList();

        // Keep every fetched video's metadata, hidden ones included, so title and thumbnail changes are recorded.
        // trackAs is null: this records versions without changing what is tracked.
        if (fetched.Count > 0)
        {
            await videos.UpsertAsync(fetched, null, cancellationToken);
        }

        var shown = includePrivate
            ? fetched
            : fetched.Where(v => string.Equals(v.PrivacyStatus, "public", StringComparison.OrdinalIgnoreCase)).ToList();
        if (shown.Count < fetched.Count)
        {
            notes.Add($"{fetched.Count - shown.Count} private and unlisted video(s) left out (includePrivate is false).");
        }

        if (batch.MissingIds.Count > 0)
        {
            notes.Add($"{batch.MissingIds.Count} upload(s) couldn't be looked up and are left out.");
        }

        var end = PacificDay.Yesterday(now);
        var start = end;
        if (shown.Count > 0)
        {
            var earliest = shown.Where(v => v.PublishedAtUtc is not null).Select(v => PacificDay.Of(v.PublishedAtUtc!.Value)).DefaultIfEmpty(end).Min();
            start = earliest < end ? earliest : end;
        }

        var metricsById = await QueryLifetimeAsync(own.ChannelId, shown, start, end, cancellationToken);
        var ctr = shown.Count == 0
            ? new Dictionary<string, StudioCtr>()
            : (await studioImports.LatestForAsync(own.ChannelId, shown.Select(v => v.Id).ToList(), cancellationToken)).ToDictionary(p => p.Key, p => p.Value);

        var shortsMax = options.Value.ShortsMaxDurationSeconds;
        var rows = shown.Select(v =>
        {
            metricsById.TryGetValue(v.Id, out var m);
            return new MyVideoRow(
                v.Id,
                v.Title,
                v.PrivacyStatus,
                v.PublishedAtUtc,
                v.Duration is { } d ? (int)Math.Round(d.TotalSeconds) : null,
                VideoFormatClassifier.Classify(v.Duration, shortsMax),
                m?.Views,
                m?.WatchMinutes,
                m?.AvdSeconds,
                m?.AvgPercentViewed,
                m?.SubscribersGained,
                m?.Likes,
                m?.Comments,
                m?.Shares,
                ctr.GetValueOrDefault(v.Id));
        }).ToList();

        notes.Add($"Lifetime numbers from {start:yyyy-MM-dd} to {end:yyyy-MM-dd} (Pacific days). YouTube reports a video's first day or two late, so very new videos can show empty numbers.");
        if (shown.Count > 0 && ctr.Count == 0)
        {
            notes.Add("No Studio export covers these videos; thumbnail impressions and CTR aren't in the API (use import_studio_export).");
        }

        return new MyVideosReport(own.ChannelId, own.Handle, own.Title, start, end, rows, now, notes);
    }

    public async Task<MyChannelReport> GetChannelAnalyticsAsync(string? channel, int periodDays, CancellationToken cancellationToken)
    {
        var own = await auth.ResolveAsync(channel, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var notes = new List<string>();

        var days = Math.Clamp(periodDays, 1, MaxPeriodDays);
        if (days != periodDays)
        {
            notes.Add($"periodDays must be 1 to {MaxPeriodDays}; used {days}.");
        }

        var end = PacificDay.Yesterday(now);
        var start = end.AddDays(-(days - 1));
        var previousEnd = start.AddDays(-1);
        var previousStart = previousEnd.AddDays(-(days - 1));

        var daily = await analytics.QueryAsync(
            own.ChannelId, new AnalyticsQuery(start, end, DailyMetrics, ["day"], Sort: "day"), cancellationToken);
        var previous = await analytics.QueryAsync(
            own.ChannelId, new AnalyticsQuery(previousStart, previousEnd, TotalsMetrics), cancellationToken);
        var top = await analytics.QueryAsync(
            own.ChannelId,
            new AnalyticsQuery(start, end, ["views", "estimatedMinutesWatched", "averageViewDuration"], ["video"], Sort: "-views", MaxResults: 10),
            cancellationToken);
        var traffic = await analytics.QueryAsync(
            own.ChannelId,
            new AnalyticsQuery(start, end, ["views", "estimatedMinutesWatched"], ["insightTrafficSourceType"], Sort: "-views"),
            cancellationToken);

        var dailyRows = new List<ChannelDay>();
        for (var i = 0; i < daily.Rows.Count; i++)
        {
            if (!DateOnly.TryParseExact(daily.Text(i, "day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                continue;
            }

            dailyRows.Add(new ChannelDay(
                date, daily.Number(i, "views"), daily.Number(i, "estimatedMinutesWatched"), daily.Number(i, "averageViewDuration"),
                daily.Number(i, "subscribersGained"), daily.Number(i, "subscribersLost")));
        }

        var window = $"{start:yyyy-MM-dd} to {end:yyyy-MM-dd} (Pacific days)";
        var previousWindow = $"{previousStart:yyyy-MM-dd} to {previousEnd:yyyy-MM-dd} (Pacific days)";
        var totals = Totals(
            dailyRows.Sum(d => d.Views ?? 0), dailyRows.Sum(d => d.WatchMinutes ?? 0),
            dailyRows.Sum(d => d.SubscribersGained ?? 0), dailyRows.Sum(d => d.SubscribersLost ?? 0), window, days);
        var previousTotals = previous.Rows.Count == 0
            ? Totals(0, 0, 0, 0, previousWindow, days)
            : Totals(
                previous.Number(0, "views") ?? 0, previous.Number(0, "estimatedMinutesWatched") ?? 0,
                previous.Number(0, "subscribersGained") ?? 0, previous.Number(0, "subscribersLost") ?? 0, previousWindow, days);

        var changes = new List<MetricChange>
        {
            Change("views", totals.Views, previousTotals.Views, window, days),
            Change("estimatedMinutesWatched", totals.WatchMinutes, previousTotals.WatchMinutes, window, days),
            Change("averageViewDuration", totals.AvdSeconds.Value, previousTotals.AvdSeconds.Value, window, days),
            Change("subscribersGained", totals.SubscribersGained, previousTotals.SubscribersGained, window, days),
            Change("subscribersLost", totals.SubscribersLost, previousTotals.SubscribersLost, window, days),
        };

        var topTitles = await TitlesAsync(own.ChannelId, Enumerable.Range(0, top.Rows.Count).Select(i => top.Text(i, "video")).OfType<string>().ToList(), cancellationToken);
        var topRows = Enumerable.Range(0, top.Rows.Count)
            .Select(i => new TopVideoRow(top.Text(i, "video") ?? string.Empty, topTitles.GetValueOrDefault(top.Text(i, "video") ?? string.Empty), top.Number(i, "views"), top.Number(i, "estimatedMinutesWatched"), top.Number(i, "averageViewDuration")))
            .Where(r => r.VideoId.Length > 0)
            .ToList();

        var trafficRows = Enumerable.Range(0, traffic.Rows.Count)
            .Select(i =>
            {
                var views = traffic.Number(i, "views");
                return new TrafficSourceRow(
                    traffic.Text(i, "insightTrafficSourceType") ?? "UNKNOWN",
                    views,
                    traffic.Number(i, "estimatedMinutesWatched"),
                    Share(views, totals.Views, window));
            })
            .ToList();

        if (dailyRows.Count < days)
        {
            notes.Add($"Only {dailyRows.Count} of {days} days have data; YouTube Analytics leaves out days with no data, so daily rows can be fewer than the period.");
        }

        notes.Add($"Period {start:yyyy-MM-dd} to {end:yyyy-MM-dd} against {previousStart:yyyy-MM-dd} to {previousEnd:yyyy-MM-dd} (Pacific days; today is left out because YouTube reports it late).");
        notes.Add("Calculated numbers (period AVD, net subscribers, changes, traffic shares) carry their formula and aren't YouTube metrics. Top video titles come from stored metadata, or one Data API lookup (1 unit) for those not stored.");

        return new MyChannelReport(
            own.ChannelId, own.Handle, own.Title, days, start, end, previousStart, previousEnd,
            dailyRows, totals, previousTotals, changes, topRows, trafficRows, now, notes);
    }

    public async Task<MyVideoAnalysis> AnalyzeVideoAsync(string video, string? channel, CancellationToken cancellationToken)
    {
        var videoId = YouTubeInput.ParseVideoId(video);
        var own = await auth.ResolveAsync(channel, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var notes = new List<string>();

        var v = await FindOwnVideoAsync(own, videoId, cancellationToken);
        await videos.UpsertAsync([v], null, cancellationToken);

        var end = PacificDay.Yesterday(now);
        var published = v.PublishedAtUtc is { } p ? PacificDay.Of(p) : end;
        var start = published < end ? published : end;
        var filter = $"video=={videoId}";
        var duration = v.Duration?.TotalSeconds;
        var format = VideoFormatClassifier.Classify(v.Duration, options.Value.ShortsMaxDurationSeconds);

        var daily = await analytics.QueryAsync(
            own.ChannelId, new AnalyticsQuery(start, end, VideoDailyMetrics, ["day"], filter, "day"), cancellationToken);
        var days = ParseDays(daily);

        var retention = await RetentionAsync(own.ChannelId, start, end, filter, duration, format == VideoFormat.Short, cancellationToken);

        var traffic = await analytics.QueryAsync(
            own.ChannelId, new AnalyticsQuery(start, end, ["views", "averageViewDuration"], ["insightTrafficSourceType"], filter, "-views"), cancellationToken);
        var searchTerms = await analytics.QueryAsync(
            own.ChannelId,
            new AnalyticsQuery(start, end, ["views"], ["insightTrafficSourceDetail"], $"{filter};insightTrafficSourceType=={TrafficGrouper.SearchSource}", "-views", 25),
            cancellationToken);
        var audience = await analytics.QueryAsync(
            own.ChannelId, new AnalyticsQuery(start, end, ["views", "averageViewDuration", "averageViewPercentage"], ["subscribedStatus"], filter), cancellationToken);

        var window = $"{start:yyyy-MM-dd} to {end:yyyy-MM-dd} (Pacific days)";
        var lifetimeViews = days.Sum(d => d.Views ?? 0);
        var lifetimeMinutes = days.Sum(d => d.WatchMinutes ?? 0);
        var viewsOverTime = new ViewsOverTime(
            days, FirstDays(days, published, 2, end), FirstDays(days, published, 7, end), FirstDays(days, published, 28, end), lifetimeViews);

        var avd = Avd(lifetimeViews, lifetimeMinutes, window);
        var weightedPercent = lifetimeViews > 0
            ? new CalculatedMetric("average_percentage_viewed", days.Sum(d => (d.AvgPercentViewed ?? 0) * (d.Views ?? 0)) / lifetimeViews, "percent", Confidence.High,
                "sum(daily averageViewPercentage x daily views) / views", window, (int)Math.Min(lifetimeViews, int.MaxValue), [CalculatedNote])
            : CalculatedMetric.Unavailable("average_percentage_viewed", "percent", "sum(daily averageViewPercentage x daily views) / views", "no views yet");
        var watch = new WatchSummary(
            avd, avd.Value is { } s ? TimeSpan.FromSeconds(Math.Round(s)).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture) : null,
            weightedPercent, lifetimeMinutes, duration is { } d ? (int)Math.Round(d) : null);

        var sources = Enumerable.Range(0, traffic.Rows.Count)
            .Select(i => new TrafficSource(traffic.Text(i, "insightTrafficSourceType") ?? "UNKNOWN", (long)(traffic.Number(i, "views") ?? 0), traffic.Number(i, "averageViewDuration")))
            .ToList();
        var split = TrafficGrouper.Group(sources);
        var trafficViews = sources.Sum(t => t.Views);
        var trafficSection = new TrafficSection(
            sources,
            ShareOf("packaging_share_percent", split.PackagingShare, trafficViews, window, "views from Suggested, Browse features (SUBSCRIBER), Shorts feed, channel and other YouTube pages, notifications / all views x 100"),
            ShareOf("search_share_percent", split.SearchShare, trafficViews, window, "views from YouTube search / all views x 100"),
            ShareOf("other_share_percent", split.OtherShare, trafficViews, window, "views from every other source / all views x 100"),
            Enumerable.Range(0, searchTerms.Rows.Count)
                .Select(i => new SearchTerm(searchTerms.Text(i, "insightTrafficSourceDetail") ?? string.Empty, searchTerms.Number(i, "views")))
                .Where(t => t.Term.Length > 0)
                .ToList());

        var audienceRows = Enumerable.Range(0, audience.Rows.Count)
            .Select(i => new AudienceRow(audience.Text(i, "subscribedStatus") ?? "UNKNOWN", audience.Number(i, "views"), audience.Number(i, "averageViewDuration"), audience.Number(i, "averageViewPercentage")))
            .ToList();

        var changes = await PackagingChangesAsync(videoId, days, published, end, cancellationToken);
        if (changes.Count == 0)
        {
            notes.Add("No title or thumbnail changes recorded. PersonalVidIQ records them from when it first saw the video (this tool, get_my_videos or refresh_tracked), within the last 30 days.");
        }

        var ctr = (await studioImports.LatestForAsync(own.ChannelId, [videoId], cancellationToken)).GetValueOrDefault(videoId);
        if (ctr is null)
        {
            notes.Add("Thumbnail impressions and CTR aren't in the API; import a Studio export (import_studio_export) to see them here.");
        }

        notes.Add($"Numbers cover {window}. YouTube reports a video's latest day or two late.");
        notes.Add("Packaging share is a proxy for how well the title and thumbnail pull viewers in, not CTR.");
        if (retention.Summary?.Looping == true)
        {
            notes.Add("Some retention values are above 100%: Shorts loop, so these are rewatches.");
        }

        return new MyVideoAnalysis(
            own.ChannelId, own.Handle, videoId, v.Title, v.PrivacyStatus, v.PublishedAtUtc, watch.DurationSeconds, format, start, end,
            viewsOverTime, watch, retention, trafficSection, audienceRows, changes, ctr, now, notes);
    }

    public const int MaxCompared = 10;

    public async Task<MyVideoComparison> CompareVideosAsync(IReadOnlyList<string>? videoInputs, int? latest, string? channel, CancellationToken cancellationToken)
    {
        if ((videoInputs is { Count: > 0 }) == latest.HasValue)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "Give either videos (1 to 10 ids or URLs) or latest (1 to 10), not both and not neither.");
        }

        if (latest is < 1 or > MaxCompared || videoInputs is { Count: > MaxCompared })
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"Compare 1 to {MaxCompared} videos at a time.");
        }

        var own = await auth.ResolveAsync(channel, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var notes = new List<string>();

        var ids = videoInputs is not null
            ? videoInputs.Select(YouTubeInput.ParseVideoId).Distinct().ToList()
            : (await data.GetUploadsAsync(own.ChannelId, latest!.Value, cancellationToken)).Select(u => u.VideoId).ToList();

        var batch = ids.Count == 0 ? new VideoBatch([], []) : await data.GetVideosAsync(own.ChannelId, ids, cancellationToken);
        var byId = batch.Videos.ToDictionary(x => x.Id);
        var notOwn = ids.Where(id => !byId.TryGetValue(id, out var x) || x.ChannelId != own.ChannelId).ToList();
        if (notOwn.Count > 0)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput,
                $"Not on {own.Title} ({own.Handle}): {string.Join(", ", notOwn)}. Compare videos from one connected channel at a time.");
        }

        var list = ids.Select(id => byId[id]).ToList();
        if (list.Count > 0)
        {
            await videos.UpsertAsync(list, null, cancellationToken);
        }

        var end = PacificDay.Yesterday(now);
        var earliest = list.Where(x => x.PublishedAtUtc is not null).Select(x => PacificDay.Of(x.PublishedAtUtc!.Value)).DefaultIfEmpty(end).Min();
        var lifetime = await QueryLifetimeAsync(own.ChannelId, list, earliest < end ? earliest : end, end, cancellationToken);
        var ctr = (await studioImports.LatestForAsync(own.ChannelId, ids, cancellationToken)).ToDictionary(p => p.Key, p => p.Value);

        var shortsMax = options.Value.ShortsMaxDurationSeconds;
        var rows = new List<ComparedVideo>();
        foreach (var x in list)
        {
            var published = x.PublishedAtUtc is { } p ? PacificDay.Of(p) : end;
            var start = published < end ? published : end;
            var weekEnd = Min(published.AddDays(6), end);
            var filter = $"video=={x.Id}";
            var format = VideoFormatClassifier.Classify(x.Duration, shortsMax);

            var week = await analytics.QueryAsync(own.ChannelId, new AnalyticsQuery(start, weekEnd < start ? start : weekEnd, ["views"], Filters: filter), cancellationToken);
            var retention = await RetentionAsync(own.ChannelId, start, end, filter, x.Duration?.TotalSeconds, format == VideoFormat.Short, cancellationToken);
            var traffic = await analytics.QueryAsync(
                own.ChannelId, new AnalyticsQuery(start, end, ["views", "averageViewDuration"], ["insightTrafficSourceType"], filter, "-views"), cancellationToken);

            var sources = Enumerable.Range(0, traffic.Rows.Count)
                .Select(i => new TrafficSource(traffic.Text(i, "insightTrafficSourceType") ?? "UNKNOWN", (long)(traffic.Number(i, "views") ?? 0), traffic.Number(i, "averageViewDuration")))
                .ToList();
            var split = TrafficGrouper.Group(sources);
            var trafficViews = sources.Sum(t => t.Views);
            var window = $"{start:yyyy-MM-dd} to {end:yyyy-MM-dd} (Pacific days)";
            lifetime.TryGetValue(x.Id, out var m);

            rows.Add(new ComparedVideo(
                x.Id, x.Title, x.PublishedAtUtc, format,
                IsPartial(published, 7, end),
                week.Number(0, "views"),
                m?.Views, m?.AvdSeconds, m?.AvgPercentViewed,
                retention.Summary?.Hook,
                ShareOf("packaging_share_percent", split.PackagingShare, trafficViews, window, "views from Suggested, Browse features (SUBSCRIBER), Shorts feed, channel and other YouTube pages, notifications / all views x 100"),
                ShareOf("search_share_percent", split.SearchShare, trafficViews, window, "views from YouTube search / all views x 100"),
                m?.SubscribersGained,
                ctr.GetValueOrDefault(x.Id)));
        }

        notes.Add("Rankings are highest first; a video with no value for a measure is left out of that ranking, never counted as zero.");
        notes.Add("Hook is the share still watching at 30 s (10% of the length under 5 minutes, 25% for Shorts). Packaging share is a proxy for title and thumbnail pull, not CTR.");
        if (ctr.Count == 0)
        {
            notes.Add("No Studio export covers these videos, so there's no CTR ranking (use import_studio_export).");
        }

        return new MyVideoComparison(own.ChannelId, own.Handle, rows, ComparisonRanker.Rank(rows), now, notes);
    }

    private static readonly string[] VideoDailyMetrics = ["views", "estimatedMinutesWatched", "averageViewDuration", "averageViewPercentage", "subscribersGained"];

    /// <summary>The video must belong to the resolved channel; otherwise name the connected channel that owns it, if any.</summary>
    private async Task<VideoData> FindOwnVideoAsync(OwnChannel own, string videoId, CancellationToken cancellationToken)
    {
        var batch = await data.GetVideosAsync(own.ChannelId, [videoId], cancellationToken);
        var found = batch.Videos.FirstOrDefault(x => x.Id == videoId);
        if (found is not null && found.ChannelId == own.ChannelId)
        {
            return found;
        }

        var connected = await auth.ListAsync(cancellationToken);
        if (found is not null && connected.FirstOrDefault(c => c.ChannelId == found.ChannelId) is { } owner)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput,
                $"That video belongs to your channel {owner.Title} ({owner.Handle}), not {own.Title}. Call again with channel: \"{owner.Handle}\".");
        }

        if (found is null)
        {
            foreach (var other in connected.Where(c => c.ChannelId != own.ChannelId && c.State != OAuth.SignInState.Expired))
            {
                var otherBatch = await data.GetVideosAsync(other.ChannelId, [videoId], cancellationToken);
                if (otherBatch.Videos.Any(x => x.Id == videoId && x.ChannelId == other.ChannelId))
                {
                    throw new YouTubeApiException(YouTubeErrorKind.InvalidInput,
                        $"That video belongs to your channel {other.Title} ({other.Handle}), not {own.Title}. Call again with channel: \"{other.Handle}\".");
                }
            }
        }

        throw new YouTubeApiException(YouTubeErrorKind.InvalidInput,
            $"Video {videoId} isn't on any of your connected channels. analyze_my_video only works for your own videos; use analyze_video for anyone's public video.");
    }

    private async Task<RetentionSection> RetentionAsync(
        string channelId, DateOnly start, DateOnly end, string filter, double? duration, bool isShort, CancellationToken cancellationToken)
    {
        if (duration is not > 0)
        {
            return new RetentionSection(null, "The video's length is unknown.");
        }

        AnalyticsTable table;
        try
        {
            table = await analytics.QueryAsync(
                channelId,
                new AnalyticsQuery(start, end, ["audienceWatchRatio", "relativeRetentionPerformance"], ["elapsedVideoTimeRatio"], filter),
                cancellationToken);
        }
        catch (YouTubeApiException ex) when (ex.Kind is YouTubeErrorKind.InvalidInput or YouTubeErrorKind.Other)
        {
            return new RetentionSection(null, $"YouTube didn't return a retention curve: {ex.Message}");
        }

        var points = Enumerable.Range(0, table.Rows.Count)
            .Select(i => (Ratio: table.Number(i, "elapsedVideoTimeRatio"), Watch: table.Number(i, "audienceWatchRatio"), Relative: table.Number(i, "relativeRetentionPerformance")))
            .Where(x => x.Ratio is not null && x.Watch is not null)
            .Select(x => new RetentionPoint(x.Ratio!.Value, x.Watch!.Value, x.Relative))
            .ToList();
        return points.Count == 0
            ? new RetentionSection(null, "YouTube has no retention data for this video yet.")
            : new RetentionSection(RetentionAnalyzer.Summarize(points, duration.Value, isShort), null);
    }

    private async Task<List<PackagingChange>> PackagingChangesAsync(
        string videoId, IReadOnlyList<VideoDay> days, DateOnly published, DateOnly end, CancellationToken cancellationToken)
    {
        var versions = await videos.GetVersionsAsync(videoId, cancellationToken);
        var changes = new List<PackagingChange>();
        for (var i = 1; i < versions.Count; i++)
        {
            var change = MetadataChangeDetector.Compare(versions[i - 1], versions[i]);
            if ((change & (MetadataChange.Title | MetadataChange.Thumbnail)) == 0)
            {
                continue;
            }

            var day = PacificDay.Of(versions[i].CapturedAtUtc);
            var changed = new List<string>();
            if (change.HasFlag(MetadataChange.Title)) changed.Add("title");
            if (change.HasFlag(MetadataChange.Thumbnail)) changed.Add("thumbnail");
            if (change.HasFlag(MetadataChange.Description)) changed.Add("description");
            if (change.HasFlag(MetadataChange.Tags)) changed.Add("tags");

            changes.Add(new PackagingChange(
                versions[i].CapturedAtUtc,
                changed,
                change.HasFlag(MetadataChange.Title) ? versions[i - 1].Title : null,
                change.HasFlag(MetadataChange.Title) ? versions[i].Title : null,
                change.HasFlag(MetadataChange.Thumbnail) ? versions[i].ThumbnailUrl : null,
                Period(days, Max(day.AddDays(-7), published), day.AddDays(-1)),
                Period(days, day, Min(day.AddDays(6), end))));
        }

        return changes;
    }

    private static List<VideoDay> ParseDays(AnalyticsTable table)
    {
        var result = new List<VideoDay>();
        for (var i = 0; i < table.Rows.Count; i++)
        {
            if (DateOnly.TryParseExact(table.Text(i, "day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                result.Add(new VideoDay(date, table.Number(i, "views"), table.Number(i, "estimatedMinutesWatched"), table.Number(i, "averageViewDuration"),
                    table.Number(i, "averageViewPercentage"), table.Number(i, "subscribersGained")));
            }
        }

        return result;
    }

    /// <summary>YouTube reports a video's latest days late, so a window ending within this many days of "yesterday" isn't complete yet.</summary>
    internal const int ReportingLagDays = 2;

    /// <summary>True when the window published..published+days-1 isn't fully reported by <paramref name="end"/> (yesterday, Pacific).</summary>
    private static bool IsPartial(DateOnly published, int days, DateOnly end) => published.AddDays(days - 1) > end.AddDays(-ReportingLagDays);

    private static WindowTotal FirstDays(IReadOnlyList<VideoDay> days, DateOnly published, int count, DateOnly end) =>
        new(count, days.Where(d => d.Date >= published && d.Date < published.AddDays(count)).Sum(d => d.Views ?? 0), IsPartial(published, count, end));

    private static PeriodNumbers Period(IReadOnlyList<VideoDay> days, DateOnly start, DateOnly end)
    {
        var inWindow = days.Where(d => d.Date >= start && d.Date <= end).ToList();
        var views = inWindow.Sum(d => d.Views ?? 0);
        return new PeriodNumbers(start, end, inWindow.Count, views, Avd(views, inWindow.Sum(d => d.WatchMinutes ?? 0), $"{start:yyyy-MM-dd} to {end:yyyy-MM-dd} (Pacific days)"));
    }

    private static CalculatedMetric Avd(double views, double minutes, string window) => views > 0
        ? new CalculatedMetric("average_view_duration", minutes * 60 / views, "seconds", Confidence.High, "estimatedMinutesWatched x 60 / views", window, (int)Math.Min(views, int.MaxValue), [CalculatedNote])
        : CalculatedMetric.Unavailable("average_view_duration", "seconds", "estimatedMinutesWatched x 60 / views", "no views in the window");

    private static CalculatedMetric ShareOf(string name, double fraction, double totalViews, string window, string formula) => totalViews > 0
        ? new CalculatedMetric(name, Math.Round(fraction * 100, 1), "percent", Confidence.High, formula, window, (int)Math.Min(totalViews, int.MaxValue), [CalculatedNote])
        : CalculatedMetric.Unavailable(name, "percent", formula, "no traffic source data");

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private async Task<Dictionary<string, VideoLifetime>> QueryLifetimeAsync(
        string channelId, IReadOnlyList<VideoData> shown, DateOnly start, DateOnly end, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, VideoLifetime>();

        // At most 50 uploads are listed, so this is one query; the batching only guards against that limit being raised.
        foreach (var ids in shown.Select(v => v.Id).Chunk(FilterBatchSize))
        {
            var table = await analytics.QueryAsync(
                channelId, new AnalyticsQuery(start, end, LifetimeMetrics, ["video"], $"video=={string.Join(',', ids)}"), cancellationToken);
            for (var i = 0; i < table.Rows.Count; i++)
            {
                if (table.Text(i, "video") is { } id)
                {
                    result[id] = new VideoLifetime(
                        table.Number(i, "views"), table.Number(i, "estimatedMinutesWatched"), table.Number(i, "averageViewDuration"),
                        table.Number(i, "averageViewPercentage"), table.Number(i, "subscribersGained"), table.Number(i, "likes"),
                        table.Number(i, "comments"), table.Number(i, "shares"));
                }
            }
        }

        return result;
    }

    /// <summary>Titles from stored videos first (no quota), then one bearer videos.list call for the rest, whose metadata is upserted without tracking.</summary>
    private async Task<Dictionary<string, string>> TitlesAsync(string channelId, IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var titles = new Dictionary<string, string>();
        var missing = new List<string>();
        foreach (var id in ids.Distinct())
        {
            var stored = await videos.FindAsync(id, cancellationToken);
            if (stored is { Title.Length: > 0 })
            {
                titles[id] = stored.Title;
            }
            else
            {
                missing.Add(id);
            }
        }

        if (missing.Count > 0)
        {
            var batch = await data.GetVideosAsync(channelId, missing, cancellationToken);
            if (batch.Videos.Count > 0)
            {
                await videos.UpsertAsync(batch.Videos, null, cancellationToken);
            }

            foreach (var v in batch.Videos)
            {
                titles[v.Id] = v.Title;
            }
        }

        return titles;
    }

    private const string CalculatedNote = "Calculated by PersonalVidIQ from YouTube Analytics totals; not a YouTube metric.";

    private static ChannelTotals Totals(double views, double minutes, double gained, double lost, string window, int days)
    {
        var avd = views > 0
            ? new CalculatedMetric("average_view_duration", minutes * 60 / views, "seconds", Confidence.High, "estimatedMinutesWatched x 60 / views", window, (int)Math.Min(views, int.MaxValue), [CalculatedNote])
            : CalculatedMetric.Unavailable("average_view_duration", "seconds", "estimatedMinutesWatched x 60 / views", "no views in the period");
        var net = new CalculatedMetric("net_subscribers", gained - lost, "subscribers", Confidence.High, "subscribersGained - subscribersLost", window, days, [CalculatedNote]);
        return new ChannelTotals(views, minutes, gained, lost, avd, net);
    }

    /// <summary>Percent change from the previous period; unavailable when the previous value is zero or unknown.</summary>
    private static MetricChange Change(string metric, double? current, double? previous, string window, int days)
    {
        const string formula = "(current - previous) / previous x 100";
        var name = $"{metric}_change_percent";
        var percent = current is { } c && previous is { } p && p != 0
            ? new CalculatedMetric(name, (c - p) / p * 100, "percent", Confidence.High, formula, window, days, [CalculatedNote])
            : CalculatedMetric.Unavailable(name, "percent", formula, previous is null or 0 ? "the previous period's value was zero or unknown" : "the current value is unknown");
        return new MetricChange(metric, current, previous, percent);
    }

    private static CalculatedMetric Share(double? views, double totalViews, string window)
    {
        const string formula = "source views / period views x 100";
        return views is { } v && totalViews > 0
            ? new CalculatedMetric("traffic_share_percent", Math.Round(v / totalViews * 100, 1), "percent", Confidence.High, formula, window, (int)Math.Min(totalViews, int.MaxValue), [CalculatedNote])
            : CalculatedMetric.Unavailable("traffic_share_percent", "percent", formula, "the period has no views");
    }

    private sealed record VideoLifetime(
        double? Views, double? WatchMinutes, double? AvdSeconds, double? AvgPercentViewed, double? SubscribersGained, double? Likes, double? Comments, double? Shares);
}
