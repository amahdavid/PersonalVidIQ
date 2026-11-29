using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Services;

public sealed record StudioImportReport(
    string ChannelId, string ChannelHandle, int Imported, IReadOnlyList<string> VideoIds, DateOnly Start, DateOnly End, string SourceFileName, IReadOnlyList<string> Notes);

/// <summary>
/// Loads a YouTube Studio export so impressions and CTR (not in the API) sit next to the Analytics numbers. Only files
/// under the user's home folder, ZIP or CSV, up to 10 MB. Rows are the user's own file, kept until replaced or cleared.
/// </summary>
public sealed class StudioImportService(
    IOwnChannelAuth auth,
    IOwnChannelDataClient data,
    IStudioExportReader reader,
    IStudioImportStore store,
    TimeProvider timeProvider,
    string? homeFolder = null) : IStudioImportService
{
    public const long MaxFileBytes = 10 * 1024 * 1024;

    private readonly string _home = Path.GetFullPath(homeFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public async Task<StudioImportReport> ImportAsync(string path, string? channel, string? video, DateOnly? start, DateOnly? end, CancellationToken cancellationToken)
    {
        var full = CheckPath(path);
        var own = await auth.ResolveAsync(channel, cancellationToken);
        StudioExport export;
        try
        {
            export = reader.Read(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            throw Invalid($"PersonalVidIQ can't read that file ({ex.GetType().Name}). If it's in Downloads, macOS may need to allow access to that folder, or move the file elsewhere in your home folder. A damaged ZIP needs downloading again.");
        }

        var notes = new List<string>();

        var rangeStart = export.Start ?? start;
        var rangeEnd = export.End ?? end;
        if (rangeStart is null || rangeEnd is null)
        {
            throw Invalid("The export's date range isn't in its file name. Give startDate and endDate (yyyy-MM-dd), the range you picked in Studio.");
        }

        if (rangeEnd < rangeStart)
        {
            throw Invalid("endDate is before startDate.");
        }

        var perVideo = export.Rows.Where(r => !r.IsTotal && r.VideoId is not null).ToList();
        List<(string VideoId, StudioRow Row)> toSave;
        if (perVideo.Count > 0)
        {
            await CheckExportChannelAsync(own, export.NameFromFile, notes, cancellationToken);
            toSave = perVideo.Select(r => (r.VideoId!, r)).ToList();
            if (video is not null)
            {
                notes.Add("This is a channel-wide export with one row per video, so the video argument was ignored.");
            }
        }
        else if (export.Rows.FirstOrDefault(r => r.IsTotal) is { } total)
        {
            var id = video is not null ? YouTubeInput.ParseVideoId(video) : await MatchTitleAsync(own.ChannelId, export.NameFromFile, cancellationToken);
            toSave = [(id, total)];
        }
        else
        {
            throw Invalid($"The export has no rows to import. Headers found: {string.Join(", ", export.Headers)}.");
        }

        var now = timeProvider.GetUtcNow();
        var fileName = Path.GetFileName(Path.TrimEndingDirectorySeparator(full));
        var rows = toSave.Select(x => new StudioImport
        {
            ChannelId = own.ChannelId,
            VideoId = x.VideoId,
            Impressions = x.Row.Impressions,
            CtrPercent = x.Row.CtrPercent,
            Views = x.Row.Views,
            WatchHours = x.Row.WatchHours,
            Subscribers = x.Row.Subscribers,
            RangeStart = rangeStart.Value,
            RangeEnd = rangeEnd.Value,
            ImportedAtUtc = now,
            SourceFileName = fileName.Length > 300 ? fileName[..300] : fileName,
        }).ToList();
        await store.UpsertAsync(rows, cancellationToken);

        notes.Add($"Imported {rows.Count} video(s) for {rangeStart:yyyy-MM-dd} to {rangeEnd:yyyy-MM-dd}. CTR shows up in get_my_videos, analyze_my_video and compare_my_videos with this range.");
        return new StudioImportReport(own.ChannelId, own.Handle, rows.Count, rows.Select(r => r.VideoId).ToList(), rangeStart.Value, rangeEnd.Value, fileName, notes);
    }

    public async Task<int> ClearAsync(string? channel, CancellationToken cancellationToken)
    {
        var own = await auth.ResolveAsync(channel, cancellationToken);
        return await store.ClearAsync(own.ChannelId, cancellationToken);
    }

    private string CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw Invalid("Give the path to the Studio export (the ZIP in Downloads, its folder, or Table data.csv).");
        }

        var expanded = path.Trim().StartsWith('~') ? Path.Combine(_home, path.Trim()[1..].TrimStart('/')) : path.Trim();
        var full = Path.GetFullPath(expanded);
        var home = _home.EndsWith(Path.DirectorySeparatorChar) ? _home : _home + Path.DirectorySeparatorChar;
        if (!full.StartsWith(home, StringComparison.Ordinal))
        {
            throw Invalid("Only files inside your home folder can be imported.");
        }

        if (Directory.Exists(full))
        {
            return full;
        }

        var ext = Path.GetExtension(full);
        if (!string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase) && !string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("Only a Studio export ZIP, its folder, or a .csv can be imported.");
        }

        var info = new FileInfo(full);
        if (!info.Exists)
        {
            throw Invalid($"No file at {full}.");
        }

        if (info.Length > MaxFileBytes)
        {
            throw Invalid("That file is over 10 MB, which is too big for a Studio export.");
        }

        return full;
    }

    /// <summary>A channel-wide export's file name ends with the channel's name: refuse one that belongs to another connected channel.</summary>
    private async Task CheckExportChannelAsync(OwnChannel own, string? name, List<string> notes, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name) || Same(name, own.Title))
        {
            return;
        }

        var connected = await auth.ListAsync(cancellationToken);
        if (connected.FirstOrDefault(c => c.ChannelId != own.ChannelId && Same(name, c.Title)) is { } owner)
        {
            throw Invalid($"This export is from your channel {owner.Title} ({owner.Handle}), not {own.Title}. Import it again with channel: \"{owner.Handle}\".");
        }

        notes.Add($"The export's file name says \"{name.Trim()}\", which isn't the name of {own.Title}; it was imported for {own.Title}. If that's wrong, clear it and import with the right channel.");

        static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> MatchTitleAsync(string channelId, string? name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw Invalid("This is a single-video export, and its file name doesn't include the title. Give the video (id or URL).");
        }

        var uploads = await data.GetUploadsAsync(channelId, 50, cancellationToken);
        var matches = uploads.Where(u => string.Equals(u.Title.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)).Select(u => u.VideoId).Distinct().ToList();
        return matches.Count == 1
            ? matches[0]
            : throw Invalid(matches.Count == 0
                ? $"No upload in your latest 50 is titled \"{name.Trim()}\". Give the video (id or URL)."
                : $"Several uploads are titled \"{name.Trim()}\". Give the video (id or URL).");
    }

    private static YouTubeApiException Invalid(string message) => new(YouTubeErrorKind.InvalidInput, message);
}
