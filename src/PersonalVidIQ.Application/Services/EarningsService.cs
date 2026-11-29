using System.Globalization;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// Rough ad-revenue ranges (USD) from views × RPM assumptions. A video costs 1 quota unit; a raw view count none;
/// a channel 1 unit plus, when fewer than 5 of its videos are stored, about 2 more for a live read of its latest 50 uploads.
/// </summary>
public sealed class EarningsService(
    IYouTubeDataClient youTube,
    ChannelVideoLoader loader,
    IVideoStore videos,
    ISnapshotStore snapshots,
    IOptions<EarningsOptions> earningsOptions,
    IOptions<DataCollectionOptions> collectionOptions,
    TimeProvider timeProvider) : IEarningsService
{
    public const int MinStoredVideosForShare = 5;
    public const int LiveUploadsForShare = 50;
    private const double DaysPerMonth = 30;

    private const string MonthlyChannelFormula = "channel total-views growth per day (earliest to latest snapshot) × 30 × RPM ÷ 1,000";

    public async Task<EarningsReport> EstimateAsync(EarningsQuery query, CancellationToken cancellationToken)
    {
        var given = (string?[])[query.Video, query.Channel];
        var chosen = given.Count(s => !string.IsNullOrWhiteSpace(s)) + (query.Views is null ? 0 : 1);
        if (chosen != 1)
        {
            throw Invalid("Give exactly one of video, views or channel.");
        }

        var givenRpm = ParseGivenRpm(query);
        if (query.Views is < 0)
        {
            throw Invalid("views must be 0 or more.");
        }

        if (!string.IsNullOrWhiteSpace(query.Video))
        {
            return await ForVideoAsync(query.Video, givenRpm, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(query.Channel))
        {
            return await ForChannelAsync(query.Channel, givenRpm, cancellationToken);
        }

        return ForViews(query.Views!.Value, query.Format, givenRpm);
    }

    private static YouTubeApiException Invalid(string message) => new(YouTubeErrorKind.InvalidInput, message);

    private static RpmRange? ParseGivenRpm(EarningsQuery q)
    {
        if (q.RpmLow is null && q.RpmHigh is null)
        {
            return null;
        }

        if (q.RpmLow is null || q.RpmHigh is null)
        {
            throw Invalid("Give both rpmLow and rpmHigh, or neither.");
        }

        if (double.IsNaN(q.RpmLow.Value) || double.IsNaN(q.RpmHigh.Value) || q.RpmLow < 0 || q.RpmHigh < 0)
        {
            throw Invalid("rpmLow and rpmHigh must be 0 or more.");
        }

        if (q.RpmLow > q.RpmHigh)
        {
            throw Invalid("rpmLow must not be higher than rpmHigh.");
        }

        return new RpmRange(q.RpmLow.Value, q.RpmHigh.Value, "given");
    }

    private RpmRange LongFormRpm => new(earningsOptions.Value.LongFormRpmLow, earningsOptions.Value.LongFormRpmHigh, "config");

    private RpmRange ShortsRpm => new(earningsOptions.Value.ShortsRpmLow, earningsOptions.Value.ShortsRpmHigh, "config");

    private static string CommonNote(RpmRange rpm) =>
        $"RPM used: {rpm.Low:0.####}-{rpm.High:0.####} USD per 1,000 views ({(rpm.Origin == "given" ? "given for this call" : "default assumption from the Earnings settings")}).";

    private EarningsReport ForViews(long views, VideoFormat? format, RpmRange? givenRpm)
    {
        var notes = new List<string>();
        var effective = format ?? VideoFormat.LongForm;
        if (effective == VideoFormat.Unknown)
        {
            effective = VideoFormat.LongForm;
        }

        if (givenRpm is null)
        {
            notes.Add(format is null or VideoFormat.Unknown
                ? "No format given, so the long-form RPM range was used; pass format = short to use the Shorts range."
                : $"RPM range chosen from format = {(effective == VideoFormat.Short ? "short" : "long_form")}.");
        }

        var rpm = givenRpm ?? (effective == VideoFormat.Short ? ShortsRpm : LongFormRpm);
        notes.Add(CommonNote(rpm));
        notes.AddRange(EarningsCalculator.RequiredNotes);

        var (low, high) = EarningsCalculator.ForViews(views, rpm);
        return new EarningsReport("views", EarningsCalculator.Unit, null, null, null, effective, views, null, rpm, null, null, low, high, null, null, notes);
    }

    private async Task<EarningsReport> ForVideoAsync(string video, RpmRange? givenRpm, CancellationToken cancellationToken)
    {
        var id = YouTubeInput.ParseVideoId(video);
        var batch = await youTube.GetVideosAsync([id], cancellationToken);
        var data = batch.Videos.FirstOrDefault()
            ?? throw new YouTubeApiException(YouTubeErrorKind.NotFound, $"Video {id} not found: the id may be wrong, or the video is private or removed.");

        var now = timeProvider.GetUtcNow();
        var format = VideoFormatClassifier.Classify(data.Duration, collectionOptions.Value.ShortsMaxDurationSeconds);
        var notes = new List<string>();

        if (givenRpm is null && format == VideoFormat.Unknown)
        {
            notes.Add("The video's format could not be told from its duration (live stream or premiere?), so the long-form RPM range was used.");
        }

        var rpm = givenRpm ?? (format == VideoFormat.Short ? ShortsRpm : LongFormRpm);
        notes.Add(CommonNote(rpm));
        notes.AddRange(EarningsCalculator.RequiredNotes);

        var rate = LifetimeAverage.ViewsPerDay(data.ViewCount, data.PublishedAtUtc, now);

        (CalculatedMetric Low, CalculatedMetric High) lifetime;
        (CalculatedMetric Low, CalculatedMetric High) monthly;
        if (data.ViewCount is null)
        {
            lifetime = EarningsCalculator.Unavailable("estimated_earnings", "View count is hidden or unavailable.");
            monthly = EarningsCalculator.Unavailable("estimated_earnings_per_month", "View count is hidden or unavailable.");
        }
        else
        {
            lifetime = EarningsCalculator.ForViews(data.ViewCount.Value, rpm);
            monthly = rate.Value is { } perDay
                ? EarningsCalculator.Estimate(perDay * DaysPerMonth, rpm, "estimated_earnings_per_month", $"lifetime views/day × {DaysPerMonth:0} days")
                : EarningsCalculator.Unavailable("estimated_earnings_per_month", rate.Notes.FirstOrDefault() ?? "Views per day is unavailable.");
            if (rate.Value is not null)
            {
                notes.Add("Per month assumes the video keeps its lifetime average views/day, which usually overstates an older video that has slowed down.");
            }
        }

        return new EarningsReport(
            "video", EarningsCalculator.Unit, data.Id, data.ChannelId, data.Title, format, data.ViewCount, rate, rpm, null, null,
            lifetime.Low, lifetime.High, monthly.Low, monthly.High, notes);
    }

    private async Task<EarningsReport> ForChannelAsync(string channelInput, RpmRange? givenRpm, CancellationToken cancellationToken)
    {
        var channel = await loader.GetChannelAsync(channelInput, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var retentionDays = collectionOptions.Value.SnapshotRetentionDays;
        var notes = new List<string>(EarningsCalculator.RequiredNotes);

        var growth = await GrowthPerDayAsync(channel.Id, now.AddDays(-retentionDays), retentionDays, cancellationToken);
        if (growth.Value is null)
        {
            var reason = growth.Notes.FirstOrDefault() ?? "Channel view growth is unavailable.";
            var none = EarningsCalculator.Unavailable("estimated_earnings_per_month", reason);
            notes.Add(reason);
            return new EarningsReport("channel", EarningsCalculator.Unit, null, channel.Id, channel.Title, null, channel.ViewCount, growth, givenRpm, null, null, null, null, none.Low, none.High, notes);
        }

        RpmRange rpm;
        double? share = null;
        string? basis = null;
        if (givenRpm is not null)
        {
            rpm = givenRpm;
            notes.Add("RPM given for this call applies as-is to the whole channel; Shorts and long-form are not blended.");
        }
        else
        {
            var mix = await ShortsShareAsync(channel, notes, cancellationToken);
            if (mix is null)
            {
                const string reason = "The channel's Shorts view share could not be worked out (no stored or recent videos with known views), so the RPM blend is unavailable. Pass rpmLow and rpmHigh to estimate anyway.";
                var none = EarningsCalculator.Unavailable("estimated_earnings_per_month", reason);
                notes.Add(reason);
                return new EarningsReport("channel", EarningsCalculator.Unit, null, channel.Id, channel.Title, null, channel.ViewCount, growth, null, null, null, null, null, none.Low, none.High, notes);
            }

            share = mix.Value.Share;
            basis = mix.Value.Basis;
            rpm = EarningsCalculator.Blend(LongFormRpm, ShortsRpm, share.Value);
            notes.Add($"RPM blended from the long-form and Shorts ranges by the Shorts share of views ({share.Value:P1}).");
        }

        notes.Add(CommonNote(rpm));
        var (low, high) = EarningsCalculator.Estimate(growth.Value.Value * DaysPerMonth, rpm, "estimated_earnings_per_month", growth.Window);
        return new EarningsReport("channel", EarningsCalculator.Unit, null, channel.Id, channel.Title, null, channel.ViewCount, growth, rpm, share, basis, null, null, low, high, notes);
    }

    private async Task<CalculatedMetric> GrowthPerDayAsync(string channelId, DateTimeOffset since, int retentionDays, CancellationToken cancellationToken)
    {
        const string name = "channel_views_growth_per_day";
        const string unit = "views/day";
        var points = (await snapshots.GetChannelSnapshotsAsync(channelId, since, cancellationToken))
            .Where(s => s.ViewCount is not null)
            .OrderBy(s => s.CapturedAtUtc)
            .ToList();

        if (points.Count < 2)
        {
            return CalculatedMetric.Unavailable(name, unit, MonthlyChannelFormula,
                $"Fewer than 2 stored channel snapshots in the last {retentionDays} days (need two at least 24 hours apart). Track the channel with track_channel and check back after a day.", points.Count);
        }

        var first = points[0];
        var last = points[^1];
        var span = last.CapturedAtUtc - first.CapturedAtUtc;
        if (span < TimeSpan.FromHours(24))
        {
            return CalculatedMetric.Unavailable(name, unit, MonthlyChannelFormula,
                "The earliest and latest stored channel snapshots are less than 24 hours apart; growth over a shorter span is too noisy.", points.Count);
        }

        var delta = last.ViewCount!.Value - first.ViewCount!.Value;
        if (delta < 0)
        {
            return CalculatedMetric.Unavailable(name, unit, MonthlyChannelFormula,
                "The channel's total views went down between snapshots (removed videos or counting corrections), so growth can't be used.", points.Count);
        }

        return new CalculatedMetric(
            name,
            Statistics.Round(delta / span.TotalDays),
            unit,
            span.TotalDays < 7 ? Confidence.Low : Confidence.Medium,
            "(latest total views − earliest total views) ÷ days between them",
            $"{first.CapturedAtUtc:u} → {last.CapturedAtUtc:u}",
            points.Count,
            ["Total channel views include views of older videos, and YouTube's channel counter can lag.", CalculatedMetric.Disclaimer]);
    }

    private async Task<(double Share, string Basis)?> ShortsShareAsync(PersonalVidIQ.Application.DTOs.YouTube.ChannelData channel, List<string> notes, CancellationToken cancellationToken)
    {
        var shortsMax = collectionOptions.Value.ShortsMaxDurationSeconds;
        var since = timeProvider.GetUtcNow().AddDays(-collectionOptions.Value.SnapshotRetentionDays);

        var stored = await videos.ListByChannelAsync(channel.Id, cancellationToken);
        var histories = stored.Count == 0
            ? new Dictionary<string, IReadOnlyList<Observation>>()
            : (await snapshots.GetVideoHistoriesAsync(stored.Select(v => v.YouTubeVideoId).ToList(), since, cancellationToken)).ToDictionary(kv => kv.Key, kv => kv.Value);

        var storedViews = new List<(VideoFormat Format, long Views)>();
        foreach (var v in stored)
        {
            if (!histories.TryGetValue(v.YouTubeVideoId, out var history) || history.Count == 0)
            {
                continue;
            }

            var latest = history.OrderBy(o => o.AtUtc).Last();
            if (latest.Views is not { } latestViews)
            {
                continue;
            }

            storedViews.Add((VideoFormatClassifier.Classify(v.DurationSeconds is { } s ? TimeSpan.FromSeconds(s) : null, shortsMax), latestViews));
        }

        if (storedViews.Count >= MinStoredVideosForShare)
        {
            var share = ShareOf(storedViews);
            if (share is not null)
            {
                var basis = $"latest stored view counts of {storedViews.Count} stored videos";
                AddExcludedNote(notes, storedViews);
                notes.Add($"Shorts share worked out from the {basis} (units: views, not video counts).");
                return (share.Value, basis);
            }
        }

        var uploads = await loader.GetRecentUploadsAsync(channel, LiveUploadsForShare, cancellationToken);
        List<(VideoFormat Format, long Views)> live = uploads
            .Where(u => u.ViewCount is not null)
            .Select(u => (Format: VideoFormatClassifier.Classify(u.Duration, shortsMax), Views: u.ViewCount!.Value))
            .ToList();
        var liveShare = ShareOf(live);
        if (liveShare is null)
        {
            return null;
        }

        AddExcludedNote(notes, live);
        var liveBasis = $"current views of the channel's latest {live.Count.ToString(CultureInfo.InvariantCulture)} uploads (a live read, up to {LiveUploadsForShare})";
        notes.Add(storedViews.Count < MinStoredVideosForShare
            ? $"Only {storedViews.Count} of this channel's videos are stored (fewer than {MinStoredVideosForShare}), so the Shorts share uses the latest 50 uploads read live: {liveBasis}. Units: views, not video counts."
            : $"The stored videos had no usable views, so the Shorts share uses the latest 50 uploads read live: {liveBasis}. Units: views, not video counts.");
        return (liveShare.Value, liveBasis);
    }

    private static void AddExcludedNote(List<string> notes, IReadOnlyList<(VideoFormat Format, long Views)> items)
    {
        var unknown = items.Count(i => i.Format == VideoFormat.Unknown);
        if (unknown > 0)
        {
            notes.Add($"{unknown} live/premiere video(s) without a known format were left out of the Shorts share.");
        }
    }

    /// <summary>Shorts views ÷ views of all videos whose format is known; null when there are none or they have no views.</summary>
    private static double? ShareOf(IReadOnlyList<(VideoFormat Format, long Views)> items)
    {
        var known = items.Where(i => i.Format != VideoFormat.Unknown).ToList();
        var total = known.Sum(i => i.Views);
        return total <= 0 ? null : (double)known.Where(i => i.Format == VideoFormat.Short).Sum(i => i.Views) / total;
    }
}
