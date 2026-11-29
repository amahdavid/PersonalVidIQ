using PersonalVidIQ.Application.Research;

namespace PersonalVidIQ.Application.DTOs.Analysis;

/// <summary>One kind of evidence that a channel is related to the target, and how many times it was seen.</summary>
public sealed record SimilarSignalEvidence(SimilarSignal Signal, int Count, string Meaning);

/// <summary>
/// A related channel. Subscriber count is null when the channel hides it. Counts are YouTube API values;
/// the signals are evidence found by PersonalVidIQ, not a similarity score.
/// </summary>
public sealed record SimilarChannel(
    string ChannelId,
    string Title,
    string Url,
    long? SubscriberCount,
    long? VideoCount,
    long? TotalViews,
    IReadOnlyList<SimilarSignalEvidence> Signals);

public sealed record SimilarChannelsReport(
    ChannelRefSummary Target,
    IReadOnlyList<string> TargetKeywords,
    int TargetVideosRead,
    IReadOnlyList<SimilarChannel> Channels,
    IReadOnlyList<string> Notes);
