using PersonalVidIQ.Application.DTOs.Analysis;

namespace PersonalVidIQ.Application.Interfaces;

public interface IChangeHistoryService
{
    /// <summary>Title, thumbnail, description and tag changes seen for a stored video. Reads stored data only (no quota).</summary>
    Task<ChangeHistoryReport> GetHistoryAsync(string video, CancellationToken cancellationToken);
}
