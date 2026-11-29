using PersonalVidIQ.Application.DTOs.Media;

namespace PersonalVidIQ.Application.Interfaces;

public sealed record WatchQuery(string Video, int Frames, double? StartSeconds, double? EndSeconds);

public interface IWatchService
{
    Task<WatchReport> WatchAsync(WatchQuery query, CancellationToken cancellationToken);
}
