using System.Globalization;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Research;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// Fetches live comments for up to 10 videos. Nothing is stored (comments are never persisted).
/// One videos.list call covers every video (comment count, existence); then one commentThreads.list call per 100 threads.
/// </summary>
public sealed class CommentService(IYouTubeDataClient youtube, IOptions<CommentOptions> options) : ICommentService
{
    private const int MaxVideos = 10;
    private const int MaxThreadsPerVideo = 100;
    private const int TopCount = 10;
    private const string TruncationMarker = "… [truncated]";

    public async Task<CommentReport> GetCommentsAsync(CommentQuery query, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (query.Videos.Count is 0 or > MaxVideos)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"Give 1 to {MaxVideos} videos (got {query.Videos.Count}).");
        }

        var ids = query.Videos.Select(YouTubeInput.ParseVideoId).Distinct(StringComparer.Ordinal).ToList();
        var notes = new List<string>();
        var maxPerVideo = Math.Clamp(query.MaxPerVideo, 1, MaxThreadsPerVideo);
        if (maxPerVideo != query.MaxPerVideo)
        {
            notes.Add($"maxPerVideo was {query.MaxPerVideo}; using {maxPerVideo} (allowed range 1-{MaxThreadsPerVideo}).");
        }

        var batch = await youtube.GetVideosAsync(ids, cancellationToken);
        var known = batch.Videos.ToDictionary(v => v.Id, StringComparer.Ordinal);

        var budget = settings.MaxTotalComments;
        var videos = new List<VideoComments>(ids.Count);
        var cut = new List<CutShortVideo>();

        foreach (var id in ids)
        {
            if (!known.TryGetValue(id, out var info))
            {
                videos.Add(Unavailable(id, null, null, "Video not found: the id may be wrong, or the video is private or removed."));
                continue;
            }

            if (budget <= 0)
            {
                videos.Add(Build(id, info, [], settings));
                cut.Add(new CutShortVideo(id, maxPerVideo, 0, maxPerVideo));
                continue;
            }

            var fetch = await FetchAsync(id, query, maxPerVideo, budget, cancellationToken);
            if (fetch.UnavailableReason is not null)
            {
                videos.Add(Unavailable(id, info.Title, info.CommentCount, fetch.UnavailableReason));
                continue;
            }

            budget -= fetch.Used;
            videos.Add(Build(id, info, fetch.Threads, settings));
            if (fetch.CutByCap)
            {
                cut.Add(new CutShortVideo(id, maxPerVideo, fetch.Threads.Count, maxPerVideo - fetch.Threads.Count));
            }
        }

        if (cut.Count > 0)
        {
            notes.Add($"The {settings.MaxTotalComments}-comment total was reached, so some videos are cut short (see cutShort). Request fewer videos or a lower maxPerVideo to cover them all.");
        }

        if (!query.IncludeReplies)
        {
            notes.Add("Replies were not requested (includeReplies = false); replyCount still shows how many each comment has.");
        }

        notes.Add("Comments are fetched live and not stored. 'looksLikeQuestion' is a simple heuristic (a question mark, or a sentence starting with a question word), not language understanding.");

        return new CommentReport(
            query.Order.ToString().ToLowerInvariant(),
            videos.Sum(v => v.CommentsFetched),
            settings.MaxTotalComments,
            videos,
            cut,
            notes);
    }

    private sealed record Fetch(IReadOnlyList<CommentData> Threads, int Used, bool CutByCap, string? UnavailableReason);

    private async Task<Fetch> FetchAsync(string id, CommentQuery query, int maxPerVideo, int budget, CancellationToken cancellationToken)
    {
        var threads = new List<CommentData>();
        var used = 0;
        string? token = null;
        var leftover = false;

        try
        {
            do
            {
                var page = await youtube.GetCommentThreadsAsync(id, query.Order, token, cancellationToken);
                foreach (var thread in page.Threads)
                {
                    if (threads.Count >= maxPerVideo)
                    {
                        break;
                    }

                    if (used >= budget)
                    {
                        leftover = true;
                        break;
                    }

                    used++;
                    var replies = query.IncludeReplies ? thread.Replies.Take(budget - used).ToList() : [];
                    used += replies.Count;
                    threads.Add(thread with { Replies = replies });
                }

                token = page.NextPageToken;
            }
            while (token is not null && threads.Count < maxPerVideo && used < budget);
        }
        catch (YouTubeApiException ex) when (ex.Reason == "commentsDisabled")
        {
            return new Fetch([], 0, false, "Comments are turned off for this video.");
        }
        catch (YouTubeApiException ex) when (ex.Kind == YouTubeErrorKind.NotFound)
        {
            return new Fetch([], 0, false, "Video not found: it may be private or removed.");
        }

        var cutByCap = threads.Count < maxPerVideo && used >= budget && (leftover || token is not null);
        return new Fetch(threads, used, cutByCap, null);
    }

    private static VideoComments Unavailable(string id, string? title, long? commentCount, string reason) => new(
        id, title, false, reason, commentCount, 0, 0, 0,
        CalculatedMetric.Unavailable("question_share", "fraction", QuestionShareFormula, reason),
        [], []);

    private const string QuestionShareFormula = "comments flagged as questions / comments fetched (threads plus included replies)";

    private VideoComments Build(string id, VideoData info, IReadOnlyList<CommentData> threads, CommentOptions settings)
    {
        var views = threads.Select(t => ToView(t, settings)).ToList();
        var all = views.SelectMany(v => v.Replies.Prepend(v)).ToList();
        var flagged = all.Count(c => c.LooksLikeQuestion);

        var share = all.Count == 0
            ? CalculatedMetric.Unavailable("question_share", "fraction", QuestionShareFormula, "No comments were fetched.")
            : new CalculatedMetric(
                "question_share",
                (double)flagged / all.Count,
                "fraction",
                all.Count < 20 ? Confidence.Low : all.Count < 100 ? Confidence.Medium : Confidence.High,
                QuestionShareFormula,
                $"the {all.Count.ToString(CultureInfo.InvariantCulture)} comments fetched, not every comment on the video",
                all.Count,
                ["Question detection is a simple heuristic.", "The sample is the comments YouTube returned first for the chosen order, so it is not a random sample.", CalculatedMetric.Disclaimer]);

        var top = views
            .Select((v, index) => (v, index))
            .OrderByDescending(x => x.v.LikeCount)
            .ThenBy(x => x.index)
            .Take(TopCount)
            .Select(x => x.v with { Replies = [] })
            .ToList();

        return new VideoComments(id, info.Title, true, null, info.CommentCount, views.Count, all.Count, flagged, share, top, views);
    }

    private CommentView ToView(CommentData c, CommentOptions settings)
    {
        var truncated = c.Text.Length > settings.MaxCommentChars;
        var text = truncated ? CutText(c.Text, settings.MaxCommentChars) + TruncationMarker : c.Text;
        return new CommentView(
            c.Id,
            text,
            truncated,
            c.LikeCount,
            c.ReplyCount,
            c.PublishedAtUtc,
            c.IsFromVideoOwner,
            QuestionHeuristic.IsQuestion(c.Text, settings.QuestionWords),
            c.Replies.Select(r => ToView(r, settings)).ToList());
    }

    private static string CutText(string text, int max) =>
        text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
}
