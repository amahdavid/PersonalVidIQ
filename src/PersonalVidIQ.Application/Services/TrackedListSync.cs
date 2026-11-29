using System.Text.Json;
using System.Text.RegularExpressions;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Services;

public sealed record TrackedExportReport(string Path, int Channels, int Videos, DateTimeOffset ExportedAtUtc);

public sealed record TrackedImportReport(
    string Path,
    IReadOnlyList<string> ChannelsAdded,
    IReadOnlyList<string> VideosAdded,
    int AlreadyTracked,
    IReadOnlyList<string> Failed,
    IReadOnlyList<string> Notes);

/// <summary>
/// Shares the tracked list between Macs (DECISIONS.md #14): a small JSON file of channel and video IDs only, never
/// stats or titles, so it isn't YouTube data subject to the 30-day rule. Import only adds what's missing and never
/// untracks; each Mac then builds its own snapshot history with refresh_tracked.
/// </summary>
public sealed partial class TrackedListSync(ITrackingService tracking, TimeProvider timeProvider)
{
    public const string Format = "personalvidiq-tracked";
    public const int Version = 1;

    /// <summary>iCloud Drive, which every Mac signed in to the same Apple ID sees.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Mobile Documents", "com~apple~CloudDocs", "PersonalVidIQ", "tracked.json");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<TrackedExportReport> ExportAsync(string path, CancellationToken cancellationToken)
    {
        var list = await tracking.ListTrackedAsync(cancellationToken);
        var file = new TrackedFile(
            Format,
            Version,
            timeProvider.GetUtcNow(),
            list.Channels.Select(c => (string?)c.Channel.ChannelId).Distinct().ToList(),
            list.ManuallyTrackedVideos.Select(v => (string?)v.VideoId).Distinct().ToList());

        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(file, Json), cancellationToken);
        File.Move(temp, full, overwrite: true); // a half-written file never replaces a good one

        return new TrackedExportReport(full, file.Channels!.Count, file.Videos!.Count, file.ExportedAtUtc);
    }

    public async Task<TrackedImportReport> ImportAsync(string path, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(path);
        var file = await ReadAsync(full, cancellationToken);
        var current = await tracking.ListTrackedAsync(cancellationToken);
        var trackedChannels = current.Channels.Select(c => c.Channel.ChannelId).ToHashSet(StringComparer.Ordinal);
        var trackedVideos = current.ManuallyTrackedVideos.Select(v => v.VideoId).ToHashSet(StringComparer.Ordinal);

        var channelsAdded = new List<string>();
        var videosAdded = new List<string>();
        var failed = new List<string>();
        var already = 0;

        foreach (var id in (file.Channels ?? []).Distinct())
        {
            if (!ChannelIdPattern().IsMatch(id ?? string.Empty))
            {
                failed.Add($"{id}: not a channel ID (UC…), skipped.");
            }
            else if (trackedChannels.Contains(id!))
            {
                already++;
            }
            else
            {
                try
                {
                    await tracking.TrackChannelAsync(id!, cancellationToken);
                    channelsAdded.Add(id!);
                }
                catch (YouTubeApiException ex) when (ex.Kind is not YouTubeErrorKind.QuotaExceeded)
                {
                    failed.Add($"{id}: {ex.Message}");
                }
            }
        }

        foreach (var id in (file.Videos ?? []).Distinct())
        {
            if (!VideoIdPattern().IsMatch(id ?? string.Empty))
            {
                failed.Add($"{id}: not a video ID, skipped.");
            }
            else if (trackedVideos.Contains(id!))
            {
                already++;
            }
            else
            {
                try
                {
                    await tracking.TrackVideoAsync(id!, cancellationToken);
                    videosAdded.Add(id!);
                }
                catch (YouTubeApiException ex) when (ex.Kind is not YouTubeErrorKind.QuotaExceeded)
                {
                    failed.Add($"{id}: {ex.Message}");
                }
            }
        }

        var notes = new List<string>
        {
            "Import only adds; anything tracked only on this Mac stays tracked. Untrack on each Mac separately.",
            "Run refresh_tracked (or personalvidiq collect) to start building this Mac's own history for the new items.",
        };
        return new TrackedImportReport(full, channelsAdded, videosAdded, already, failed, notes);
    }

    private static async Task<TrackedFile> ReadAsync(string full, CancellationToken cancellationToken)
    {
        if (!File.Exists(full))
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput,
                $"No tracked list at {full}. Run personalvidiq export-tracked on the other Mac first (and let iCloud Drive finish syncing).");
        }

        TrackedFile? file;
        try
        {
            file = JsonSerializer.Deserialize<TrackedFile>(await File.ReadAllTextAsync(full, cancellationToken), Json);
        }
        catch (JsonException)
        {
            file = null;
        }

        return file is { Format: Format, Version: Version }
            ? file
            : throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"{full} isn't a PersonalVidIQ tracked list (format {Format}, version {Version}).");
    }

    private sealed record TrackedFile(string? Format, int Version, DateTimeOffset ExportedAtUtc, List<string?>? Channels, List<string?>? Videos);

    [GeneratedRegex(@"^UC[A-Za-z0-9_-]{22}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelIdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdPattern();
}
