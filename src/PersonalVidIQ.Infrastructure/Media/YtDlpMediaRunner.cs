using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Infrastructure.Media;

/// <summary>
/// Reads YouTube's player data through yt-dlp and ffmpeg. Children are started with an argument list (no shell),
/// only for a validated 11-character video id, and with a PATH that works even when Claude Desktop starts us
/// with a minimal environment.
/// </summary>
public sealed class YtDlpMediaRunner(IOptions<MediaOptions> options, IProcessRunner processRunner) : IMediaToolRunner
{
    private const string InstallHint = "Install with: brew install yt-dlp ffmpeg";
    private const string UpgradeHint = "Try: brew upgrade yt-dlp";

    private readonly MediaOptions _options = options.Value;

    public async Task<VideoMediaInfo> GetInfoAsync(string videoId, CancellationToken cancellationToken)
    {
        var id = YouTubeInput.ParseVideoId(videoId);
        var result = await RunYtDlpAsync(
            ["--skip-download", "-J", "--no-warnings", "--no-playlist", WatchUrl(id)],
            TimeSpan.FromSeconds(_options.TranscriptTimeoutSeconds),
            cancellationToken);

        try
        {
            using var doc = JsonDocument.Parse(result.StdOut);
            return ParseInfo(id, doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw new YouTubeApiException(YouTubeErrorKind.MediaToolFailed, $"yt-dlp returned data that could not be read. {UpgradeHint}", inner: ex);
        }
    }

    public async Task<string> DownloadCaptionJson3Async(string videoId, CaptionTrackInfo track, CancellationToken cancellationToken)
    {
        var id = YouTubeInput.ParseVideoId(videoId);
        if (track.Language.Length == 0 || track.Language.StartsWith('-') || track.Language.Contains(',') || track.Language.Contains('/'))
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"'{track.Language}' is not a usable caption language code.");
        }

        var folder = MediaTempFolder.Create();
        try
        {
            await RunYtDlpAsync(
                [
                    "--skip-download",
                    track.IsAutomatic ? "--write-auto-subs" : "--write-subs",
                    "--sub-langs", track.Language,
                    "--sub-format", "json3",
                    "--no-warnings",
                    "--no-playlist",
                    "-o", Path.Combine(folder, "%(id)s.%(ext)s"),
                    WatchUrl(id),
                ],
                TimeSpan.FromSeconds(_options.TranscriptTimeoutSeconds),
                cancellationToken);

            var file = Directory.EnumerateFiles(folder, "*.json3").FirstOrDefault()
                ?? throw new YouTubeApiException(YouTubeErrorKind.NoCaptions, $"yt-dlp did not produce a '{track.Language}' caption file for this video.");
            return await File.ReadAllTextAsync(file, cancellationToken);
        }
        finally
        {
            TryDelete(folder);
        }
    }

    public Task<IReadOnlyList<FrameImage>> GetFramesAsync(string videoId, IReadOnlyList<double> timestamps, CancellationToken cancellationToken) =>
        throw new NotImplementedException("Frame extraction is implemented in a later task.");

    public async Task<MediaToolStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var yt = await ProbeVersionAsync(_options.YtDlpPath, ["--version"], cancellationToken);
        var ff = await ProbeVersionAsync(_options.FfmpegPath, ["-version"], cancellationToken);
        return new MediaToolStatus(
            yt is not null,
            yt,
            ff is not null,
            ff is null ? null : ff.StartsWith("ffmpeg version ", StringComparison.Ordinal) ? ff["ffmpeg version ".Length..].Split(' ')[0] : ff);
    }

    private async Task<string?> ProbeVersionAsync(string path, string[] args, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var result = await processRunner.RunAsync(CreateStartInfo(path, args), TimeSpan.FromSeconds(10), cancellationToken);
            return result is { ExitCode: 0, TimedOut: false }
                ? result.StdOut.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private async Task<ProcessResult> RunYtDlpAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!File.Exists(_options.YtDlpPath))
        {
            throw new YouTubeApiException(YouTubeErrorKind.MediaToolMissing, $"yt-dlp was not found at '{_options.YtDlpPath}'. {InstallHint}");
        }

        ProcessResult result;
        try
        {
            result = await processRunner.RunAsync(CreateStartInfo(_options.YtDlpPath, args), timeout, cancellationToken);
        }
        catch (Win32Exception ex)
        {
            throw new YouTubeApiException(YouTubeErrorKind.MediaToolMissing, $"yt-dlp could not be started from '{_options.YtDlpPath}'. {InstallHint}", inner: ex);
        }

        if (result.TimedOut)
        {
            throw new YouTubeApiException(YouTubeErrorKind.MediaToolFailed, $"yt-dlp timed out after {(int)timeout.TotalSeconds} s.");
        }

        if (result.ExitCode != 0)
        {
            throw MapFailure(result);
        }

        return result;
    }

    private static YouTubeApiException MapFailure(ProcessResult result)
    {
        var lines = result.StdErr.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var tail = string.Join(" | ", lines.TakeLast(3));

        if (lines.Any(l => l.Contains("Private video", StringComparison.OrdinalIgnoreCase)
            || l.Contains("members-only", StringComparison.OrdinalIgnoreCase)
            || l.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase)
            || l.Contains("This video is not available", StringComparison.OrdinalIgnoreCase)
            || l.Contains("has been removed", StringComparison.OrdinalIgnoreCase)))
        {
            return new YouTubeApiException(YouTubeErrorKind.VideoUnavailable, $"The video is private, members-only, removed or otherwise unavailable. yt-dlp said: {tail}");
        }

        return new YouTubeApiException(YouTubeErrorKind.MediaToolFailed, $"yt-dlp exited with code {result.ExitCode}. Last output: {tail}. {UpgradeHint}");
    }

    private ProcessStartInfo CreateStartInfo(string fileName, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(fileName) { UseShellExecute = false, RedirectStandardInput = true };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        // Claude Desktop starts us with PATH=/usr/bin:/bin; yt-dlp also needs Deno, which Homebrew puts in /opt/homebrew/bin.
        var folders = new List<string> { "/opt/homebrew/bin" };
        foreach (var binary in new[] { _options.YtDlpPath, _options.FfmpegPath })
        {
            var folder = Path.GetDirectoryName(binary);
            if (!string.IsNullOrEmpty(folder))
            {
                folders.Add(folder);
            }
        }

        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries));
        info.Environment["PATH"] = string.Join(':', folders.Distinct(StringComparer.Ordinal));
        return info;
    }

    private static VideoMediaInfo ParseInfo(string videoId, JsonElement root)
    {
        var language = Str(root, "language");
        var tracks = new List<CaptionTrackInfo>();
        AddTracks(root, "subtitles", isAutomatic: false, language, tracks);
        AddTracks(root, "automatic_captions", isAutomatic: true, language, tracks);

        var liveStatus = Str(root, "live_status");
        var isLive = (root.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True)
            || liveStatus is "is_live" or "is_upcoming";

        return new VideoMediaInfo(
            Str(root, "id") ?? videoId,
            Str(root, "title") ?? string.Empty,
            root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0,
            language,
            isLive,
            Str(root, "availability"),
            tracks);
    }

    private static void AddTracks(JsonElement root, string property, bool isAutomatic, string? language, List<CaptionTrackInfo> tracks)
    {
        if (!root.TryGetProperty(property, out var map) || map.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var entry in map.EnumerateObject())
        {
            if (entry.Name == "live_chat")
            {
                continue;
            }

            // yt-dlp marks a video's own auto track as "xx-orig". When the info has no language, that marker is the only signal,
            // so nothing else counts as original (a translated track must never be mistaken for the video's own language).
            var original = entry.Name.EndsWith("-orig", StringComparison.OrdinalIgnoreCase)
                || (language is not null
                    && (entry.Name.Equals(language, StringComparison.OrdinalIgnoreCase)
                        || entry.Name.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase)));
            tracks.Add(new CaptionTrackInfo(entry.Name, isAutomatic, original));
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string WatchUrl(string id) => $"https://www.youtube.com/watch?v={id}";

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Startup cleanup removes leftovers.
        }
    }
}
