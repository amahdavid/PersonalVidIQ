using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.Application.DTOs.Media;

public sealed record TranscriptReport(
    string VideoId,
    string Title,
    string Language,
    string Kind,
    double DurationSeconds,
    int WordCount,
    string Text,
    bool Truncated,
    double? ContinueFromSeconds,
    IReadOnlyList<string> OtherLanguages,
    IReadOnlyList<string> Notes,
    string Source = MediaSources.YtDlp);
