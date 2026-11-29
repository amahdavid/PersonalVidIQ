using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Interfaces;

/// <summary>Exactly one of <paramref name="Video"/>, <paramref name="Views"/> or <paramref name="Channel"/> is given.</summary>
public sealed record EarningsQuery(string? Video, long? Views, string? Channel, double? RpmLow, double? RpmHigh, VideoFormat? Format);

public interface IEarningsService
{
    Task<EarningsReport> EstimateAsync(EarningsQuery query, CancellationToken cancellationToken);
}
