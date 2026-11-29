using System.Text.Json.Serialization;
using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.Application.DTOs.Media;

public sealed record WatchedFrame(
    double TimestampSeconds,
    string Timestamp,
    string? TranscriptExcerpt,
    [property: JsonIgnore] byte[] Jpeg);

public sealed record WatchReport(
    string VideoId,
    string Title,
    double DurationSeconds,
    IReadOnlyList<WatchedFrame> Frames,
    IReadOnlyList<string> Notes,
    string Source = MediaSources.YtDlp);
