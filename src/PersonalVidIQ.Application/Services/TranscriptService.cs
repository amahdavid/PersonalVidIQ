using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.DTOs.Media;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Services;

public sealed class TranscriptService(
    IMediaToolRunner runner,
    ITranscriptStore store,
    IOptions<MediaOptions> options,
    TimeProvider timeProvider) : ITranscriptService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> PlayableAvailability = new(StringComparer.OrdinalIgnoreCase) { "public", "unlisted" };

    public static string SerializeSegments(IReadOnlyList<CaptionSegment> segments) => JsonSerializer.Serialize(segments, Json);

    public async Task<TranscriptReport> GetTranscriptAsync(TranscriptQuery query, CancellationToken cancellationToken)
    {
        var id = YouTubeInput.ParseVideoId(query.Video);
        if (query.StartSeconds is < 0 || query.EndSeconds is < 0
            || (query.StartSeconds is { } s && query.EndSeconds is { } e && e <= s))
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "startSeconds must be 0 or more and endSeconds must be greater than startSeconds.");
        }

        var o = options.Value;
        var languages = string.IsNullOrWhiteSpace(query.Language) ? o.PreferredCaptionLanguages : [query.Language.Trim()];

        foreach (var language in languages)
        {
            var cached = await store.GetFreshAsync(id, CaptionTrackSelector.LanguageCode(language), cancellationToken);
            if (cached is not null)
            {
                return Build(cached, query, o, languages);
            }
        }

        var info = await runner.GetInfoAsync(id, cancellationToken);
        if (info.IsLive)
        {
            throw new YouTubeApiException(YouTubeErrorKind.VideoUnavailable, "This video is live or an upcoming premiere, so it has no finished captions yet.");
        }

        if (info.Availability is not null && !PlayableAvailability.Contains(info.Availability))
        {
            throw new YouTubeApiException(YouTubeErrorKind.VideoUnavailable, $"This video is not publicly available (availability: {info.Availability}).");
        }

        var choice = CaptionTrackSelector.Choose(info.Tracks, languages)
            ?? throw new YouTubeApiException(
                YouTubeErrorKind.NoCaptions,
                "This video has no usable captions: no manual captions and no auto-generated captions in its own language. Machine translations are never used.");

        var code = CaptionTrackSelector.LanguageCode(choice.Track.Language);
        var transcript = await store.GetFreshAsync(id, code, cancellationToken);
        if (transcript is null)
        {
            var json = await runner.DownloadCaptionJson3Async(id, choice.Track, cancellationToken);
            IReadOnlyList<CaptionSegment> segments;
            try
            {
                segments = Json3Parser.Parse(json, choice.Track.IsAutomatic);
            }
            catch (JsonException ex)
            {
                throw new YouTubeApiException(YouTubeErrorKind.MediaToolFailed, "The caption file could not be read. Try: brew upgrade yt-dlp", inner: ex);
            }

            if (segments.Count == 0)
            {
                throw new YouTubeApiException(YouTubeErrorKind.NoCaptions, $"The '{code}' caption track is empty.");
            }

            transcript = new Transcript
            {
                VideoId = id,
                Language = code,
                Kind = choice.Track.IsAutomatic ? "auto_generated" : "manual",
                Title = info.Title,
                DurationSeconds = info.DurationSeconds,
                OtherLanguages = info.Tracks
                    .Where(t => !t.IsAutomatic || t.IsOriginalLanguage)
                    .Select(t => CaptionTrackSelector.LanguageCode(t.Language))
                    .Where(l => l != code)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                SegmentsJson = SerializeSegments(segments),
                FetchedAtUtc = timeProvider.GetUtcNow(),
            };
            await store.SaveAsync(transcript, cancellationToken);
        }

        return Build(transcript, query, o, languages);
    }

    public async Task<IReadOnlyList<CaptionSegment>?> GetCachedSegmentsAsync(string videoId, CancellationToken cancellationToken)
    {
        var cached = await store.GetLatestAsync(YouTubeInput.ParseVideoId(videoId), cancellationToken);
        return cached is null ? null : Deserialize(cached);
    }

    private static IReadOnlyList<CaptionSegment> Deserialize(Transcript t) =>
        JsonSerializer.Deserialize<List<CaptionSegment>>(t.SegmentsJson, Json) ?? [];

    private static TranscriptReport Build(Transcript t, TranscriptQuery query, MediaOptions o, IReadOnlyList<string> requestedLanguages)
    {
        var formatted = TranscriptFormatter.Format(Deserialize(t), query.Timestamps, query.StartSeconds, query.EndSeconds, o.MaxTranscriptChars);

        var notes = new List<string>();
        // Built per request, never stored: the same cached transcript answers requests in different languages.
        if (CaptionTrackSelector.LanguageNote(requestedLanguages, t.Language, t.Kind == "auto_generated") is { } languageNote)
        {
            notes.Add(languageNote);
        }

        if (t.Kind == "auto_generated")
        {
            notes.Add("These are YouTube's auto-generated captions in the video's own language; auto-generated captions can mishear names and terms.");
        }

        if (formatted.Truncated && formatted.ContinueFromSeconds is { } next)
        {
            notes.Add($"Output was cut at a paragraph boundary to fit the size limit. Call again with startSeconds = {next.ToString(CultureInfo.InvariantCulture)} to continue.");
        }

        if (formatted.Text.Length == 0)
        {
            notes.Add("No captions fall inside that time range.");
        }

        return new TranscriptReport(
            t.VideoId,
            t.Title,
            t.Language,
            t.Kind,
            t.DurationSeconds,
            formatted.WordCount,
            formatted.Text,
            formatted.Truncated,
            formatted.ContinueFromSeconds,
            t.OtherLanguages,
            notes);
    }
}
