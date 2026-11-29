using Microsoft.Extensions.Configuration;
using System.Diagnostics;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Infrastructure.Media;

namespace PersonalVidIQ.UnitTests.Media;

public sealed class YtDlpMediaRunnerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pvidiq-runner-" + Guid.NewGuid().ToString("N"));
    private readonly string _fakeBinary;
    private readonly string _tempRoot;
    private readonly FakeProcessRunner _process = new();

    public YtDlpMediaRunnerTests()
    {
        Directory.CreateDirectory(_dir);
        _fakeBinary = Path.Combine(_dir, "yt-dlp");
        File.WriteAllText(_fakeBinary, string.Empty);
        _tempRoot = Path.Combine(_dir, "tmp");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<ProcessStartInfo> Calls { get; } = [];
        public Func<ProcessStartInfo, ProcessResult> Respond { get; set; } = _ => new ProcessResult(0, "{}", string.Empty, false);

        public Task<ProcessResult> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls.Add(info);
            return Task.FromResult(Respond(info));
        }
    }

    private YtDlpMediaRunner Create(string? ytDlpPath = null, int watchTimeoutSeconds = 180) =>
        new(Options.Create(new MediaOptions { YtDlpPath = ytDlpPath ?? _fakeBinary, FfmpegPath = _fakeBinary, WatchTimeoutSeconds = watchTimeoutSeconds }), _process, _tempRoot);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "media", name));

    [Theory]
    [InlineData("--exec=rm")]
    [InlineData("abc;rm -rf")]
    [InlineData("https://www.youtube.com/playlist?list=PL123")]
    public async Task Rejects_unsafe_video_ids(string input)
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetInfoAsync(input, TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(_process.Calls);
    }

    [Fact]
    public async Task Passes_canonical_url_as_single_argument()
    {
        _process.Respond = _ => new ProcessResult(0, Fixture("info-es-auto-only.json"), string.Empty, false);

        await Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken);

        var call = Assert.Single(_process.Calls);
        Assert.Contains("https://www.youtube.com/watch?v=dQw4w9WgXcQ", call.ArgumentList);
        Assert.Contains("-J", call.ArgumentList);
        Assert.False(call.UseShellExecute);
        Assert.True(call.RedirectStandardInput);
    }

    [Fact]
    public async Task Sets_path_for_minimal_environment()
    {
        _process.Respond = _ => new ProcessResult(0, Fixture("info-es-auto-only.json"), string.Empty, false);

        await Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken);

        var path = _process.Calls[0].Environment["PATH"]!;
        Assert.Contains("/opt/homebrew/bin", path, StringComparison.Ordinal);
        Assert.Contains(_dir, path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_binary_reports_media_tool_missing()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(
            () => Create(Path.Combine(_dir, "nope")).GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.MediaToolMissing, ex.Kind);
        Assert.Contains("brew install yt-dlp ffmpeg", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_process.Calls);
    }

    [Fact]
    public async Task Nonzero_exit_reports_last_stderr_lines()
    {
        var stderr = string.Join('\n', Enumerable.Range(1, 10).Select(i => $"line {i}"));
        _process.Respond = _ => new ProcessResult(1, string.Empty, stderr, false);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.MediaToolFailed, ex.Kind);
        Assert.Contains("line 8", ex.Message, StringComparison.Ordinal);
        Assert.Contains("line 10", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("line 7", ex.Message, StringComparison.Ordinal);
        Assert.Contains("brew upgrade yt-dlp", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ERROR: [youtube] abc: Private video. Sign in if you've been granted access")]
    [InlineData("ERROR: [youtube] abc: Join this channel to get access to members-only content")]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm your age. This video may be inappropriate for some users.")]
    [InlineData("ERROR: [youtube] abc: This video is age-restricted and only available on YouTube.")]
    [InlineData("ERROR: [youtube] abc: This live event will begin in 3 days.")]
    [InlineData("ERROR: [youtube] abc: Premieres in 2 hours")]
    [InlineData("ERROR: [youtube] abc: SIGN IN TO CONFIRM YOUR AGE")]
    public async Task Private_or_members_video_is_unavailable(string stderr)
    {
        _process.Respond = _ => new ProcessResult(1, string.Empty, stderr, false);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.VideoUnavailable, ex.Kind);
    }

    [Fact]
    public async Task Bot_check_stays_a_media_tool_failure()
    {
        _process.Respond = _ => new ProcessResult(1, string.Empty, "ERROR: [youtube] abc: Sign in to confirm you're not a bot", false);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.MediaToolFailed, ex.Kind);
    }

    [Fact]
    public async Task Timeout_reports_media_tool_failed()
    {
        _process.Respond = _ => new ProcessResult(-1, string.Empty, string.Empty, true);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.MediaToolFailed, ex.Kind);
        Assert.Contains("timed out after 60 s", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parses_info_json()
    {
        _process.Respond = _ => new ProcessResult(0, Fixture("info-es-auto-only.json"), string.Empty, false);

        var info = await Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken);

        Assert.Equal("dQw4w9WgXcQ", info.VideoId);
        Assert.Equal(213, info.DurationSeconds);
        Assert.Equal("es", info.OriginalLanguage);
        Assert.False(info.IsLive);
        var es = Assert.Single(info.Tracks, t => t.Language == "es");
        Assert.True(es.IsAutomatic && es.IsOriginalLanguage);
        var en = Assert.Single(info.Tracks, t => t.Language == "en");
        Assert.True(en.IsAutomatic && !en.IsOriginalLanguage);
    }

    [Fact]
    public async Task Null_language_marks_only_orig_auto_track_as_original()
    {
        _process.Respond = _ => new ProcessResult(0, Fixture("info-null-language-orig.json"), string.Empty, false);

        var info = await Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken);

        Assert.Null(info.OriginalLanguage);
        Assert.Equal(4, info.Tracks.Count);
        Assert.Equal(["en-orig"], info.Tracks.Where(t => t.IsOriginalLanguage).Select(t => t.Language).ToArray());
    }

    [Fact]
    public async Task Orig_key_counts_as_original_even_when_language_is_set()
    {
        _process.Respond = _ => new ProcessResult(
            0,
            """{"id":"dQw4w9WgXcQ","title":"t","duration":5,"language":"es","automatic_captions":{"fr-orig":[{"ext":"json3"}],"es":[{"ext":"json3"}]}}""",
            string.Empty,
            false);

        var info = await Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken);

        Assert.True(info.Tracks.Single(t => t.Language == "fr-orig").IsOriginalLanguage);
        Assert.True(info.Tracks.Single(t => t.Language == "es").IsOriginalLanguage);
    }

    [Fact]
    public async Task Downloads_caption_with_exact_key_and_reads_the_file()
    {
        _process.Respond = info =>
        {
            var template = info.ArgumentList[info.ArgumentList.IndexOf("-o") + 1];
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(template)!, "dQw4w9WgXcQ.en-orig.json3"), "{\"events\":[]}");
            return new ProcessResult(0, string.Empty, string.Empty, false);
        };

        var json = await Create().DownloadCaptionJson3Async(
            "dQw4w9WgXcQ", new CaptionTrackInfo("en-orig", true, true), TestContext.Current.CancellationToken);

        Assert.Equal("{\"events\":[]}", json);
        var call = Assert.Single(_process.Calls);
        Assert.Contains("--write-auto-subs", call.ArgumentList);
        Assert.Equal("en-orig", call.ArgumentList[call.ArgumentList.IndexOf("--sub-langs") + 1]);
        Assert.Contains("json3", call.ArgumentList);
        Assert.True(Directory.Exists(_tempRoot));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task Missing_caption_file_reports_no_captions()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().DownloadCaptionJson3Async(
            "dQw4w9WgXcQ", new CaptionTrackInfo("en", false, true), TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.NoCaptions, ex.Kind);
    }

    [Fact]
    public void Preferred_languages_from_config_replace_the_default()
    {
        // Layered like the host: appsettings.json says ["en"], a later source overrides index 0.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Media:PreferredCaptionLanguages:0"] = "en" })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Media:PreferredCaptionLanguages:0"] = "es" })
            .Build();

        var bound = config.GetSection(MediaOptions.SectionName).Get<MediaOptions>()!;

        Assert.Equal(["es"], bound.PreferredCaptionLanguages);
    }

    [Fact]
    public void Empty_preferred_languages_fail_validation()
    {
        var options = new MediaOptions { PreferredCaptionLanguages = [] };
        var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
        var ok = System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
            options,
            new System.ComponentModel.DataAnnotations.ValidationContext(options),
            results,
            validateAllProperties: true);
        Assert.False(ok);
    }

    // Frames

    private static bool IsFfmpeg(ProcessStartInfo i) => i.ArgumentList.Contains("-frames:v");

    private static string Arg(ProcessStartInfo i, string flag) => i.ArgumentList[i.ArgumentList.IndexOf(flag) + 1];

    private static void WriteJpeg(ProcessStartInfo i) => File.WriteAllBytes(i.ArgumentList[^1], [0xFF, 0xD8, 0xFF]);

    [Fact]
    public async Task Frames_resolve_stream_url_then_seek_each_timestamp_with_ffmpeg()
    {
        _process.Respond = i =>
        {
            if (IsFfmpeg(i))
            {
                WriteJpeg(i);
                return new ProcessResult(0, string.Empty, string.Empty, false);
            }

            return new ProcessResult(0, "https://stream.example/v.mp4\n", string.Empty, false);
        };

        var frames = await Create().GetFramesAsync("dQw4w9WgXcQ", [10, 20.5], TestContext.Current.CancellationToken);

        Assert.Equal([10, 20.5], frames.Select(f => f.TimestampSeconds));
        Assert.Equal([0xFF, 0xD8, 0xFF], frames[0].Jpeg);
        var first = _process.Calls[0];
        Assert.Equal(["-g", "-f", "bv*[height<=480][ext=mp4]/bv*[height<=480]/w"], first.ArgumentList.Take(3));
        Assert.Contains("https://www.youtube.com/watch?v=dQw4w9WgXcQ", first.ArgumentList);
        var ff = _process.Calls.Skip(1).ToList();
        Assert.Equal(2, ff.Count);
        Assert.All(ff, c => Assert.Contains("-nostdin", c.ArgumentList));
        Assert.Equal("10", Arg(ff[0], "-ss"));
        Assert.Equal("20.5", Arg(ff[1], "-ss"));
        Assert.Equal("https://stream.example/v.mp4", Arg(ff[0], "-i"));
        Assert.Equal("1", Arg(ff[0], "-frames:v"));
        Assert.Equal("scale=640:-2", Arg(ff[0], "-vf"));
        Assert.Equal("4", Arg(ff[0], "-q:v"));
        Assert.EndsWith("f0.jpg", ff[0].ArgumentList[^1], StringComparison.Ordinal);
        Assert.True(Directory.Exists(_tempRoot));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task Frames_run_at_most_four_ffmpeg_calls_at_once()
    {
        var runner = new ConcurrencyProcessRunner(i =>
        {
            if (IsFfmpeg(i))
            {
                WriteJpeg(i);
                return new ProcessResult(0, string.Empty, string.Empty, false);
            }

            return new ProcessResult(0, "https://stream.example/v.mp4", string.Empty, false);
        });
        var sut = new YtDlpMediaRunner(Options.Create(new MediaOptions { YtDlpPath = _fakeBinary, FfmpegPath = _fakeBinary, PreferredCaptionLanguages = ["en"] }), runner);

        var frames = await sut.GetFramesAsync("dQw4w9WgXcQ", Enumerable.Range(1, 12).Select(i => (double)i).ToList(), TestContext.Current.CancellationToken);

        Assert.Equal(12, frames.Count);
        Assert.InRange(runner.MaxConcurrent, 2, 4);
    }

    private sealed class ConcurrencyProcessRunner(Func<ProcessStartInfo, ProcessResult> respond) : IProcessRunner
    {
        private int _current;
        public int MaxConcurrent { get; private set; }

        public async Task<ProcessResult> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var now = Interlocked.Increment(ref _current);
            lock (this)
            {
                MaxConcurrent = Math.Max(MaxConcurrent, now);
            }

            await Task.Delay(30, cancellationToken);
            Interlocked.Decrement(ref _current);
            return respond(info);
        }
    }

    [Fact]
    public async Task Frames_fall_back_to_a_low_quality_download_when_every_seek_fails()
    {
        string? folder = null;
        _process.Respond = i =>
        {
            if (i.ArgumentList.Contains("-g"))
            {
                return new ProcessResult(0, "https://stream.example/v.mp4", string.Empty, false);
            }

            if (i.ArgumentList.Contains("wv"))
            {
                var template = Arg(i, "-o");
                folder = Path.GetDirectoryName(template);
                File.WriteAllBytes(Path.Combine(folder!, "video.mp4"), [1]);
                return new ProcessResult(0, string.Empty, string.Empty, false);
            }

            if (IsFfmpeg(i))
            {
                if (Arg(i, "-i").StartsWith("https://", StringComparison.Ordinal))
                {
                    return new ProcessResult(1, string.Empty, "boom", false);
                }

                WriteJpeg(i);
                return new ProcessResult(0, string.Empty, string.Empty, false);
            }

            return new ProcessResult(0, string.Empty, string.Empty, false);
        };

        var frames = await Create().GetFramesAsync("dQw4w9WgXcQ", [5, 15], TestContext.Current.CancellationToken);

        Assert.Equal(2, frames.Count);
        var download = _process.Calls.Single(c => c.ArgumentList.Contains("wv"));
        Assert.EndsWith("video.%(ext)s", Arg(download, "-o"), StringComparison.Ordinal);
        Assert.EndsWith("video.mp4", _process.Calls[^1].ArgumentList[_process.Calls[^1].ArgumentList.IndexOf("-i") + 1], StringComparison.Ordinal);
        Assert.NotNull(folder);
        Assert.False(Directory.Exists(folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task Frames_return_the_successes_when_only_some_seeks_fail()
    {
        _process.Respond = i =>
        {
            if (!IsFfmpeg(i))
            {
                return new ProcessResult(0, "https://stream.example/v.mp4", string.Empty, false);
            }

            if (Arg(i, "-ss") == "20")
            {
                return new ProcessResult(1, string.Empty, "boom", false);
            }

            WriteJpeg(i);
            return new ProcessResult(0, string.Empty, string.Empty, false);
        };

        var frames = await Create().GetFramesAsync("dQw4w9WgXcQ", [10, 20, 30], TestContext.Current.CancellationToken);

        Assert.Equal([10, 30], frames.Select(f => f.TimestampSeconds));
        Assert.DoesNotContain(_process.Calls, c => c.ArgumentList.Contains("wv"));
    }

    [Fact]
    public async Task Frames_clean_up_the_temp_folder_when_yt_dlp_fails()
    {
        _process.Respond = _ => new ProcessResult(1, string.Empty, "ERROR: boom", false);

        await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetFramesAsync("dQw4w9WgXcQ", [10], TestContext.Current.CancellationToken));

        Assert.Single(_process.Calls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    private sealed class BlockingProcessRunner : IProcessRunner
    {
        public async Task<ProcessResult> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new ProcessResult(0, string.Empty, string.Empty, false);
        }
    }

    private YtDlpMediaRunner CreateBlocking(int watchTimeoutSeconds) =>
        new(Options.Create(new MediaOptions { YtDlpPath = _fakeBinary, FfmpegPath = _fakeBinary, WatchTimeoutSeconds = watchTimeoutSeconds }), new BlockingProcessRunner(), _tempRoot);

    [Fact]
    public async Task Frames_overall_timeout_reports_media_tool_failed_and_cleans_up()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(
            () => CreateBlocking(1).GetFramesAsync("dQw4w9WgXcQ", [10], TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.MediaToolFailed, ex.Kind);
        Assert.Contains("timed out", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task Frames_caller_cancellation_propagates_as_cancellation()
    {
        using var cts = new CancellationTokenSource();
        var task = CreateBlocking(180).GetFramesAsync("dQw4w9WgXcQ", [10], cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }
}
