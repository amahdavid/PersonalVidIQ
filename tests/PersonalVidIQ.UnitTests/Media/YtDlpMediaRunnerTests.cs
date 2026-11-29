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
    private readonly FakeProcessRunner _process = new();

    public YtDlpMediaRunnerTests()
    {
        Directory.CreateDirectory(_dir);
        _fakeBinary = Path.Combine(_dir, "yt-dlp");
        File.WriteAllText(_fakeBinary, string.Empty);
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

    private YtDlpMediaRunner Create(string? ytDlpPath = null) =>
        new(Options.Create(new MediaOptions { YtDlpPath = ytDlpPath ?? _fakeBinary, FfmpegPath = _fakeBinary }), _process);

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
    public async Task Private_or_members_video_is_unavailable(string stderr)
    {
        _process.Respond = _ => new ProcessResult(1, string.Empty, stderr, false);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetInfoAsync("dQw4w9WgXcQ", TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeErrorKind.VideoUnavailable, ex.Kind);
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
}
