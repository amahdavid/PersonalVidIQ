using PersonalVidIQ.Application.Services;

namespace PersonalVidIQ.Application.Interfaces;

public interface IStudioImportService
{
    /// <summary>Imports a Studio export for a connected channel. 0 Data units, or 1 when a single-video export is matched by title.</summary>
    Task<StudioImportReport> ImportAsync(string path, string? channel, string? video, DateOnly? start, DateOnly? end, CancellationToken cancellationToken);

    /// <summary>Deletes every import for the channel. Returns the number deleted.</summary>
    Task<int> ClearAsync(string? channel, CancellationToken cancellationToken);
}
