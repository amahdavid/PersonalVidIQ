using System.Globalization;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class TranscriptServiceTests
{
    private const string VideoId = "dQw4w9WgXcQ";
    private readonly FakeMediaRunner _runner = new();
    private readonly FakeTranscriptStore _store = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TranscriptService Create() =>
        new(_runner, _store, Options.Create(new MediaOptions { PreferredCaptionLanguages = ["en"] }), _time);

    private static TranscriptQuery Query(string? language = null, bool timestamps = true, double? start = null, double? end = null) =>
        new(VideoId, language, timestamps, start, end);

    private static string ManualJson => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "media", "captions-manual.json3"));

    private static VideoMediaInfo Info(params CaptionTrackInfo[] tracks) => new(VideoId, "A title", 300, "en", false, "public", tracks);

    [Fact]
    public async Task Downloads_parses_and_formats_a_manual_track()
    {
        _runner.Info = Info(new CaptionTrackInfo("en", false, true), new CaptionTrackInfo("es", false, false));
        _runner.Json = ManualJson;

        var report = await Create().GetTranscriptAsync(Query(), Ct);

        Assert.Equal(VideoId, report.VideoId);
        Assert.Equal("A title", report.Title);
        Assert.Equal("en", report.Language);
        Assert.Equal("manual", report.Kind);
        Assert.Equal(300, report.DurationSeconds);
        Assert.StartsWith("[00:00] hello everyone", report.Text, StringComparison.Ordinal);
        Assert.Equal(["es"], report.OtherLanguages);
        Assert.Equal("yt-dlp (reads YouTube's player data; not the YouTube Data API)", report.Source);
        Assert.DoesNotContain(report.Notes, n => n.Contains("mishear", StringComparison.Ordinal));
        Assert.Single(_store.Saved);
    }

    [Fact]
    public async Task Uses_the_cache_when_fresh()
    {
        _store.Rows.Add(StoredTranscript("en", fetched: _time.GetUtcNow().AddDays(-1)));

        var report = await Create().GetTranscriptAsync(Query(), Ct);

        Assert.Equal(0, _runner.InfoCalls);
        Assert.Equal(0, _runner.DownloadCalls);
        Assert.Equal("A title", report.Title);
        Assert.Contains("hello", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stale_cache_is_ignored()
    {
        _store.Rows.Add(StoredTranscript("en", fetched: _time.GetUtcNow().AddDays(-8)));
        _runner.Info = Info(new CaptionTrackInfo("en", false, true));
        _runner.Json = ManualJson;

        await Create().GetTranscriptAsync(Query(), Ct);

        Assert.Equal(1, _runner.InfoCalls);
        Assert.Equal(1, _runner.DownloadCalls);
    }

    [Fact]
    public async Task No_usable_track_throws_NoCaptions()
    {
        _runner.Info = Info(new CaptionTrackInfo("fr", true, false));

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetTranscriptAsync(Query(), Ct));

        Assert.Equal(YouTubeErrorKind.NoCaptions, ex.Kind);
        Assert.Equal(0, _runner.DownloadCalls);
    }

    [Fact]
    public async Task Live_video_throws_VideoUnavailable()
    {
        _runner.Info = Info(new CaptionTrackInfo("en", false, true)) with { IsLive = true };

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetTranscriptAsync(Query(), Ct));

        Assert.Equal(YouTubeErrorKind.VideoUnavailable, ex.Kind);
    }

    [Fact]
    public async Task Auto_track_adds_a_mishearing_note_and_orig_track_is_reported_without_suffix()
    {
        _runner.Info = Info(new CaptionTrackInfo("en-orig", true, true));
        _runner.Json = ManualJson;

        var report = await Create().GetTranscriptAsync(Query(), Ct);

        Assert.Equal("auto_generated", report.Kind);
        Assert.Equal("en", report.Language);
        Assert.Contains(report.Notes, n => n.Contains("auto-generated captions can mishear names and terms", StringComparison.Ordinal));
        Assert.Equal("en-orig", _runner.LastTrack!.Language);
        Assert.Equal("en", _store.Saved[0].Language);
    }

    [Fact]
    public async Task Manual_track_is_parsed_without_rolling_dedupe()
    {
        _runner.Info = Info(new CaptionTrackInfo("en", false, true));
        _runner.Json = """{"events":[{"tStartMs":0,"dDurationMs":1000,"segs":[{"utf8":"No."}]},{"tStartMs":1000,"dDurationMs":1000,"segs":[{"utf8":"No. way"}]}]}""";

        var report = await Create().GetTranscriptAsync(Query(timestamps: false), Ct);

        Assert.Equal("No. No. way", report.Text);
    }

    [Fact]
    public async Task Other_language_than_requested_carries_a_note()
    {
        _runner.Info = Info(new CaptionTrackInfo("es", true, true), new CaptionTrackInfo("en", true, false));
        _runner.Json = ManualJson;

        var report = await Create().GetTranscriptAsync(Query(), Ct);

        Assert.Equal("es", report.Language);
        Assert.Contains(report.Notes, n => n.Contains("not in the requested language", StringComparison.Ordinal));
        Assert.Equal("es", _runner.LastTrack!.Language);
    }

    [Fact]
    public async Task Language_note_is_built_at_read_time_from_the_requested_language()
    {
        _store.Rows.Add(StoredTranscript("es", fetched: _time.GetUtcNow()));

        var same = await Create().GetTranscriptAsync(Query("es"), Ct);
        Assert.DoesNotContain(same.Notes, n => n.Contains("not in the requested language", StringComparison.Ordinal));

        _runner.Info = Info(new CaptionTrackInfo("es", false, true));
        var other = await Create().GetTranscriptAsync(Query("en"), Ct);
        Assert.Equal("es", other.Language);
        Assert.Contains(other.Notes, n => n.Contains("not in the requested language", StringComparison.Ordinal) && n.Contains("(en)", StringComparison.Ordinal));
        Assert.All(_store.Saved, t => Assert.Null(t.Note));
    }

    [Fact]
    public async Task Continuation_note_uses_the_invariant_culture()
    {
        var segments = Enumerable.Range(0, 40).Select(i => new CaptionSegment(i * 2.5, 2.5, new string('x', 100))).ToList();
        _store.Rows.Add(new Transcript
        {
            VideoId = VideoId,
            Language = "en",
            Kind = "manual",
            SegmentsJson = TranscriptService.SerializeSegments(segments),
            FetchedAtUtc = _time.GetUtcNow(),
        });
        var service = new TranscriptService(_runner, _store, Options.Create(new MediaOptions { PreferredCaptionLanguages = ["en"], MaxTranscriptChars = 1000 }), _time);
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var report = await service.GetTranscriptAsync(Query(), Ct);

            Assert.True(report.Truncated);
            var note = Assert.Single(report.Notes, n => n.Contains("startSeconds = ", StringComparison.Ordinal));
            Assert.Matches(@"startSeconds = \d+(\.\d+)? to continue", note);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public async Task Range_and_continuation_come_from_the_cached_segments()
    {
        _store.Rows.Add(StoredTranscript("en", fetched: _time.GetUtcNow()));

        var report = await Create().GetTranscriptAsync(Query(start: 5, end: 8), Ct);

        Assert.DoesNotContain("hello everyone", report.Text, StringComparison.Ordinal);
        Assert.Contains("today we look at tactics", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejects_end_before_start()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetTranscriptAsync(Query(start: 50, end: 10), Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
    }

    [Fact]
    public async Task Cached_segments_come_from_the_store_without_running_tools()
    {
        _store.Rows.Add(StoredTranscript("en", fetched: _time.GetUtcNow()));

        var segments = await Create().GetCachedSegmentsAsync(VideoId, Ct);
        var none = await Create().GetCachedSegmentsAsync("aaaaaaaaaaa", Ct);

        Assert.NotNull(segments);
        Assert.Equal("hello everyone", segments[0].Text);
        Assert.Null(none);
        Assert.Equal(0, _runner.InfoCalls);
    }

    private Transcript StoredTranscript(string language, DateTimeOffset fetched) => new()
    {
        VideoId = VideoId,
        Language = language,
        Kind = "manual",
        Title = "A title",
        DurationSeconds = 300,
        OtherLanguages = [],
        SegmentsJson = TranscriptService.SerializeSegments(Json3Parser.Parse(ManualJson)),
        FetchedAtUtc = fetched,
    };

    private sealed class FakeMediaRunner : IMediaToolRunner
    {
        public VideoMediaInfo Info { get; set; } = new(VideoId, "t", 1, "en", false, "public", []);
        public string Json { get; set; } = "{}";
        public int InfoCalls { get; private set; }
        public int DownloadCalls { get; private set; }
        public CaptionTrackInfo? LastTrack { get; private set; }

        public Task<VideoMediaInfo> GetInfoAsync(string videoId, CancellationToken cancellationToken)
        {
            InfoCalls++;
            return Task.FromResult(Info);
        }

        public Task<string> DownloadCaptionJson3Async(string videoId, CaptionTrackInfo track, CancellationToken cancellationToken)
        {
            DownloadCalls++;
            LastTrack = track;
            return Task.FromResult(Json);
        }

        public Task<IReadOnlyList<FrameImage>> GetFramesAsync(string videoId, IReadOnlyList<double> timestamps, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MediaToolStatus> GetStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeTranscriptStore : ITranscriptStore
    {
        public List<Transcript> Rows { get; } = [];
        public List<Transcript> Saved { get; } = [];

        // "Fresh" is decided by the real store; this fake applies the same 7-day rule against a fixed clock.
        public DateTimeOffset FreshAfter { get; set; } = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero).AddDays(-7);

        public Task<Transcript?> GetFreshAsync(string videoId, string language, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.VideoId == videoId && r.Language == language && r.FetchedAtUtc >= FreshAfter));

        public Task<Transcript?> GetLatestAsync(string videoId, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.Where(r => r.VideoId == videoId && r.FetchedAtUtc >= FreshAfter).OrderByDescending(r => r.FetchedAtUtc).FirstOrDefault());

        public Task SaveAsync(Transcript transcript, CancellationToken cancellationToken)
        {
            Saved.Add(transcript);
            Rows.RemoveAll(r => r.VideoId == transcript.VideoId && r.Language == transcript.Language);
            Rows.Add(transcript);
            return Task.CompletedTask;
        }
    }
}
