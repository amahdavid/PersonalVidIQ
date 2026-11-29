# Milestone 7 Research Tools Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add six MCP tools to PersonalVidIQ: `get_video_transcript`, `watch_video`, `get_video_comments`, `get_video_change_history`, `estimate_earnings`, `find_similar_channels`.

**Architecture:** Same layers as today. Pure functions in `Application` (parsers, selectors, calculators, rankers), services in `Application/Services`, process and HTTP work in `Infrastructure`, thin tool classes in `Mcp/Tools`. yt-dlp and ffmpeg are reached only through `IMediaToolRunner`, so nothing else depends on them.

**Tech Stack:** .NET 10, ModelContextProtocol 2.4.0, EF Core 10 + Npgsql, xUnit v3 on Microsoft.Testing.Platform, yt-dlp 2026.10.21 and ffmpeg (Homebrew, already installed).

**Spec:** `docs/superpowers/specs/2026-11-27-milestone-7-research-tools-design.md`. Read it first; this plan doesn't repeat its reasoning.

## Global Constraints

- `dotnet build` treats warnings as errors; every task ends with a clean build and `dotnet test` passing.
- Nothing is written to stdout on the `mcp` path. Child-process stdout and stderr go into buffers only.
- Child processes start through `ProcessStartInfo.ArgumentList`, never a shell string. Video ids must match `^[A-Za-z0-9_-]{11}$` (via `YouTubeInput.ParseVideoId`), and only the canonical `https://www.youtube.com/watch?v=<id>` goes to yt-dlp.
- New stored data (`transcripts`, `video_metadata_versions`) is purged by `RetentionService`. Transcripts after 7 days, versions after `SnapshotRetentionDays`. Comments are never stored.
- Every tool description states its quota cost. New quota costs: `commentThreads.list` = 1, `channelSections.list` = 1.
- Transcript and frame output carries `Source = "yt-dlp (reads YouTube's player data; not the YouTube Data API)"`.
- Calculated numbers use `CalculatedMetric`. No niche-specific defaults.
- Package versions only in `Directory.Packages.props`. No new NuGet packages are expected; ask before adding one.
- Unit tests never touch network, database or real processes. YouTube is faked at the HTTP level with fixtures in `tests/PersonalVidIQ.UnitTests/Fixtures/youtube/`; media fixtures go in `tests/PersonalVidIQ.UnitTests/Fixtures/media/`.
- Config defaults (in `appsettings.json` and the options classes):
  - `Media`: `YtDlpPath` `/opt/homebrew/bin/yt-dlp`, `FfmpegPath` `/opt/homebrew/bin/ffmpeg`, `TranscriptTimeoutSeconds` 60, `WatchTimeoutSeconds` 180, `MaxFrames` 20, `FrameWidth` 640, `MaxTranscriptChars` 60000, `TranscriptCacheDays` 7, `PreferredCaptionLanguages` `["en"]`.
  - `Comments`: `MaxTotalComments` 300, `MaxCommentChars` 600, `QuestionWords` `["how","what","why","when","where","who","which","is","are","can","could","does","do","will","would","should"]`.
  - `Earnings`: `LongFormRpmLow` 1.00, `LongFormRpmHigh` 5.00, `ShortsRpmLow` 0.02, `ShortsRpmHigh` 0.10 (USD per 1,000 views).

## Review Focus

1. **Desktop's minimal PATH.** A server launched with `PATH=/usr/bin:/bin` must still find yt-dlp, ffmpeg and Deno. Test: the runner's start info sets `PATH` to include `/opt/homebrew/bin` and the configured binaries' folders (Task 1).
2. **A video id that looks like a flag or URL trick** (`--exec=rm`, `abc;rm -rf`, a playlist URL). Expected: `InvalidInput` before any process starts. Test in Task 1.
3. **A non-English video with only auto-captions.** Expected: its original-language auto track, never a machine translation into English, with a note that it isn't in the requested language. Test in Task 2.
4. **A video whose comments are disabled, inside a 3-video request.** Expected: that one marked unavailable, the other two returned. Test in Task 4.
5. **Two servers running at once** (Claude Code and Desktop). Expected: startup cleanup deletes only temp folders older than 1 hour. Test in Task 1.

---

### Task 1: Media runner foundation, errors and status

**Files:**
- Create: `src/PersonalVidIQ.Application/Options/MediaOptions.cs`
- Create: `src/PersonalVidIQ.Application/Interfaces/IMediaToolRunner.cs`
- Create: `src/PersonalVidIQ.Application/Media/MediaModels.cs`
- Create: `src/PersonalVidIQ.Infrastructure/Media/IProcessRunner.cs`, `ProcessRunner.cs`
- Create: `src/PersonalVidIQ.Infrastructure/Media/YtDlpMediaRunner.cs`
- Create: `src/PersonalVidIQ.Infrastructure/Media/MediaTempFolder.cs`
- Modify: `src/PersonalVidIQ.Application/YouTube/YouTubeApiException.cs` (new kinds)
- Modify: `src/PersonalVidIQ.Mcp/Tools/ToolGuard.cs` (labels)
- Modify: `src/PersonalVidIQ.Application/DTOs/SystemStatus.cs`, `src/PersonalVidIQ.Infrastructure/Status/SystemStatusService.cs`
- Modify: `src/PersonalVidIQ.Infrastructure/DependencyInjection.cs`, `src/PersonalVidIQ.Host/appsettings.json`, `src/PersonalVidIQ.Host/Program.cs` (startup cleanup)
- Test: `tests/PersonalVidIQ.UnitTests/Media/YtDlpMediaRunnerTests.cs`, `MediaTempFolderTests.cs`, `tests/PersonalVidIQ.UnitTests/Status/SystemStatusServiceTests.cs`

**Interfaces:**
- Produces:
  - `YouTubeErrorKind` gains `MediaToolMissing`, `MediaToolFailed`, `NoCaptions`, `VideoUnavailable`. ToolGuard labels: "Media tool missing", "Media tool failed", "No captions", "Video unavailable".
  - `record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)`; `interface IProcessRunner { Task<ProcessResult> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken ct); }`
  - `record CaptionTrackInfo(string Language, bool IsAutomatic, bool IsOriginalLanguage)`
  - `record VideoMediaInfo(string VideoId, string Title, double DurationSeconds, string? OriginalLanguage, bool IsLive, string? Availability, IReadOnlyList<CaptionTrackInfo> Tracks)`
  - `interface IMediaToolRunner`:
    - `Task<VideoMediaInfo> GetInfoAsync(string videoId, CancellationToken ct)` (`yt-dlp --skip-download -J`)
    - `Task<string> DownloadCaptionJson3Async(string videoId, CaptionTrackInfo track, CancellationToken ct)` (returns the json3 file's text)
    - `Task<IReadOnlyList<FrameImage>> GetFramesAsync(string videoId, IReadOnlyList<double> timestamps, CancellationToken ct)` (implemented in Task 3; throws `NotImplementedException` here)
    - `Task<MediaToolStatus> GetStatusAsync(CancellationToken ct)`
  - `record FrameImage(double TimestampSeconds, byte[] Jpeg)`; `record MediaToolStatus(bool YtDlpFound, string? YtDlpVersion, bool FfmpegFound, string? FfmpegVersion)`
  - `SystemStatus` gains `MediaToolStatus? Media`. Missing binaries are added to `Problems` with "Install with: brew install yt-dlp ffmpeg".
  - `MediaTempFolder.Create() -> string` (new `personalvidiq/<guid>` folder), `MediaTempFolder.CleanupStale(DateTimeOffset now, TimeSpan maxAge)`.

- [ ] **Step 1: Write failing tests**
  - `Rejects_unsafe_video_ids`: for each of `"--exec=rm"`, `"abc;rm -rf"`, `"https://www.youtube.com/playlist?list=PL123"`, `GetInfoAsync` throws `YouTubeApiException` with `Kind == InvalidInput`, and the fake `IProcessRunner` recorded 0 calls.
  - `Passes_canonical_url_as_single_argument`: for input `"dQw4w9WgXcQ"`, the recorded `ArgumentList` contains `"https://www.youtube.com/watch?v=dQw4w9WgXcQ"` and `"-J"`, and `UseShellExecute == false`.
  - `Sets_path_for_minimal_environment`: the recorded start info's `Environment["PATH"]` contains `/opt/homebrew/bin` and the folder of `YtDlpPath`.
  - `Missing_binary_reports_media_tool_missing`: with `YtDlpPath` pointing at a nonexistent file, `GetInfoAsync` throws `MediaToolMissing` and the message contains `brew install yt-dlp ffmpeg`.
  - `Nonzero_exit_reports_last_stderr_lines`: the fake returns exit 1 with 10 stderr lines; the exception is `MediaToolFailed`, the message contains the last 3 lines and `brew upgrade yt-dlp`.
  - `Private_or_members_video_is_unavailable`: stderr containing `Private video` or `members-only` maps to `VideoUnavailable`.
  - `Parses_info_json`: fixture `Fixtures/media/info-es-auto-only.json` (a Spanish video with only `automatic_captions`, including translated `en` entries) maps to `OriginalLanguage == "es"`, and the track list has `es` with `IsAutomatic && IsOriginalLanguage`, `en` with `IsAutomatic && !IsOriginalLanguage`. Original language comes from the info JSON's `language` field; an auto track is "original" when its code equals it or starts with it plus `-`.
  - `CleanupStale_keeps_recent_folders`: one folder 2 h old and one 10 min old; after cleanup only the recent one remains.
  - `Status_lists_missing_media_tools_as_problem` in `SystemStatusServiceTests`.

- [ ] **Step 2: Run them and see them fail**
  Run: `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*YtDlpMediaRunnerTests" --filter-class "*MediaTempFolderTests"`
  Expected: build errors for the missing types.

- [ ] **Step 3: Implement** the types above. `ProcessRunner` reads both streams asynchronously into `StringBuilder`s, kills the process tree on timeout or cancellation, and returns `TimedOut = true` (mapped to `MediaToolFailed` with "timed out after N s"). Register `MediaOptions` (bound and validated like the others), `IProcessRunner`, `IMediaToolRunner` as singletons. In `Program.cs`, call `MediaTempFolder.CleanupStale(now, TimeSpan.FromHours(1))` at `mcp` startup next to the purge; catch and log to stderr on failure.

- [ ] **Step 4: Run tests**
  Run: `dotnet build && dotnet test`
  Expected: all pass.

- [ ] **Step 5: Commit**
  `git commit -m "Media runner foundation: yt-dlp/ffmpeg process runner, errors, status"`

### Task 2: `get_video_transcript`

**Files:**
- Create: `src/PersonalVidIQ.Application/Media/Json3Parser.cs`, `CaptionTrackSelector.cs`, `TranscriptFormatter.cs`
- Create: `src/PersonalVidIQ.Application/Services/TranscriptService.cs`, `src/PersonalVidIQ.Application/DTOs/Media/TranscriptReport.cs`
- Create: `src/PersonalVidIQ.Domain/Entities/Transcript.cs`, `src/PersonalVidIQ.Application/Interfaces/ITranscriptStore.cs`, `src/PersonalVidIQ.Infrastructure/Persistence/TranscriptStore.cs`
- Create: `src/PersonalVidIQ.Mcp/Tools/MediaTools.cs`
- Modify: `PersonalVidIQDbContext.cs`, `RetentionService.cs` and `RetentionResult` (add `TranscriptsDeleted`), DI files
- Create: migration `AddTranscripts`
- Test: `tests/PersonalVidIQ.UnitTests/Media/Json3ParserTests.cs`, `CaptionTrackSelectorTests.cs`, `TranscriptFormatterTests.cs`, `tests/PersonalVidIQ.UnitTests/Services/TranscriptServiceTests.cs`, `tests/PersonalVidIQ.IntegrationTests/Persistence/RetentionTests.cs`

**Interfaces:**
- Consumes: `IMediaToolRunner.GetInfoAsync`, `DownloadCaptionJson3Async`, `CaptionTrackInfo` (Task 1).
- Produces:
  - `record CaptionSegment(double StartSeconds, double DurationSeconds, string Text)`; `static IReadOnlyList<CaptionSegment> Json3Parser.Parse(string json)`
  - `record TrackChoice(CaptionTrackInfo Track, string? Note)`; `static TrackChoice? CaptionTrackSelector.Choose(IReadOnlyList<CaptionTrackInfo> tracks, IReadOnlyList<string> preferredLanguages)`
  - `record FormattedTranscript(string Text, int WordCount, bool Truncated, double? ContinueFromSeconds)`; `static FormattedTranscript TranscriptFormatter.Format(IReadOnlyList<CaptionSegment> segments, bool timestamps, double? start, double? end, int maxChars)`
  - `interface ITranscriptService { Task<TranscriptReport> GetTranscriptAsync(TranscriptQuery query, CancellationToken ct); }`; `record TranscriptQuery(string Video, string? Language, bool Timestamps, double? StartSeconds, double? EndSeconds)`
  - `TranscriptReport(VideoId, Title, Language, Kind ("manual" | "auto_generated"), DurationSeconds, WordCount, Text, Truncated, ContinueFromSeconds, OtherLanguages, Notes, Source)`
  - `ITranscriptStore { Task<Transcript?> GetFreshAsync(string videoId, string language, CancellationToken ct); Task SaveAsync(Transcript t, CancellationToken ct); }`. Entity `Transcript` stores the parsed segments as JSON (`jsonb`) so the formatter can re-run with any range.
  - Used by Task 3: `ITranscriptService.GetCachedSegmentsAsync(string videoId, CancellationToken ct) -> Task<IReadOnlyList<CaptionSegment>?>` (cache only, never runs yt-dlp).

- [ ] **Step 1: Write failing tests**
  - Json3Parser: `Parses_events_into_segments` (fixture `Fixtures/media/captions-manual.json3`: first segment start 0.0, text "hello everyone"); `Drops_newline_only_and_empty_append_events`; `Collapses_rolling_auto_caption_duplicates` (fixture `captions-auto.json3`: no two adjacent segments with identical text).
  - CaptionTrackSelector, with preferred `["en"]`:
    - manual `en` + auto `en` (original) → manual `en`, note null;
    - auto `en` (original) only → auto `en`;
    - Spanish video: manual `es`, auto `en` (translated) → manual `es`, note says not in requested language;
    - Spanish video: auto `es` (original), auto `en` (translated) → auto `es`, **never** the `en` track (Review Focus 3);
    - only translated tracks → `null`.
  - TranscriptFormatter: `Groups_into_about_30_second_paragraphs_with_mm_ss` (paragraph starts `[00:00]`, `[00:31]`...); `Hours_use_h_mm_ss` (`[1:02:05]`); `Applies_range` (`start: 60, end: 120` returns only segments overlapping 60–120); `Truncates_at_last_whole_paragraph` (with `maxChars: 200`: `Text.Length <= 200`, `Truncated`, `ContinueFromSeconds` equals the next paragraph's start).
  - TranscriptService (fakes): uses the cache when fresh (0 runner calls); `No_usable_track_throws_NoCaptions`; `Live_video_throws_VideoUnavailable`; the report's `Source` equals the global constant and `Notes` includes "auto-generated captions can mishear names and terms" for auto tracks.
  - Retention integration: a transcript 8 days old is deleted, a 1-day-old one kept.

- [ ] **Step 2: Run them and see them fail**
  Run: `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*Json3ParserTests" --filter-class "*CaptionTrackSelectorTests" --filter-class "*TranscriptFormatterTests" --filter-class "*TranscriptServiceTests"`
  Expected: build errors.

- [ ] **Step 3: Implement** the types above, the `transcripts` table (video id + language unique, kind, segments jsonb, fetched at), and the migration: `dotnet ef migrations add AddTranscripts --project src/PersonalVidIQ.Infrastructure --output-dir Persistence/Migrations`. The tool:
  `get_video_transcript(video, language?, timestamps = true, startSeconds?, endSeconds?)`, Title "Get video transcript", ReadOnly, OpenWorld. Description: "A video's captions as text (manual captions preferred, else YouTube's auto-generated captions in the video's own language; never machine translations). Long transcripts come back in parts: call again with startSeconds = continueFromSeconds. Uses yt-dlp, not the YouTube API: 0 quota units. Cached for 7 days."

- [ ] **Step 4: Run tests**
  Run: `dotnet build && dotnet test`
  Expected: all pass, including the model-without-migration guard.

- [ ] **Step 5: Commit**
  `git commit -m "Add get_video_transcript via yt-dlp captions"`

### Task 3: `watch_video`

**Files:**
- Create: `src/PersonalVidIQ.Application/Media/FrameTimestampPlanner.cs`, `src/PersonalVidIQ.Application/Services/WatchService.cs`, `src/PersonalVidIQ.Application/DTOs/Media/WatchReport.cs`
- Modify: `src/PersonalVidIQ.Infrastructure/Media/YtDlpMediaRunner.cs` (`GetFramesAsync`), `src/PersonalVidIQ.Mcp/Tools/MediaTools.cs`
- Test: `tests/PersonalVidIQ.UnitTests/Media/FrameTimestampPlannerTests.cs`, `YtDlpMediaRunnerTests.cs` (frames), `tests/PersonalVidIQ.UnitTests/Services/WatchServiceTests.cs`

**Interfaces:**
- Consumes: `IMediaToolRunner.GetInfoAsync`, `GetFramesAsync`, `FrameImage` (Task 1); `ITranscriptService.GetCachedSegmentsAsync`, `CaptionSegment` (Task 2).
- Produces:
  - `static IReadOnlyList<double> FrameTimestampPlanner.Plan(double durationSeconds, int frames, double? start, double? end)`
  - `interface IWatchService { Task<WatchReport> WatchAsync(WatchQuery query, CancellationToken ct); }`; `record WatchQuery(string Video, int Frames, double? StartSeconds, double? EndSeconds)`
  - `record WatchReport(string VideoId, string Title, double DurationSeconds, IReadOnlyList<WatchedFrame> Frames, IReadOnlyList<string> Notes, string Source)`; `record WatchedFrame(double TimestampSeconds, string Timestamp, string? TranscriptExcerpt, byte[] Jpeg)`

- [ ] **Step 1: Write failing tests**
  - Planner: `Whole_video_skips_first_and_last_percent` (duration 1000, 10 frames: first ≥ 10, last ≤ 990, evenly spaced); `Range_is_respected` (start 0, end 30, 6 frames: all within 0–30); `Clamps_frames_to_4_to_20`; `End_past_duration_is_clamped`.
  - Runner frames (fake process runner): first call is `yt-dlp -g -f "bv*[height<=480][ext=mp4]/bv*[height<=480]/w"`; then one ffmpeg call per timestamp with args `-ss <t> -i <url> -frames:v 1 -vf scale=640:-2 -q:v 4 <tmp>/f<n>.jpg`; at most 4 ffmpeg calls run at once; when every ffmpeg seek fails, it falls back to `yt-dlp -f "wv*" -o <tmp>/video.%(ext)s` and extracts from the file; the temp folder no longer exists afterwards, on success or failure.
  - WatchService: attaches the cached transcript paragraph overlapping each frame; with no cached transcript, `TranscriptExcerpt` is null and Notes says "No cached transcript; call get_video_transcript first to see what's said at each frame"; live video → `VideoUnavailable`.

- [ ] **Step 2: Run them and see them fail**
  Run: `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*FrameTimestampPlannerTests" --filter-class "*WatchServiceTests"`
  Expected: build errors.

- [ ] **Step 3: Implement.** The tool returns `CallToolResult` rather than a DTO: one `TextContentBlock` with the report serialized as JSON without the image bytes, followed by one `ImageContentBlock` (mime `image/jpeg`) per frame in timestamp order. Check how ModelContextProtocol 2.4.0 expects image data (base64 string vs bytes) and how `ToolGuard` should wrap a `CallToolResult`. `watch_video(video, frames = 10, startSeconds?, endSeconds?)`, Title "Watch a video (frames)". Description: "Still frames from a video, returned as images with timestamps and the transcript line at each frame when a transcript is cached. 4-20 frames, evenly spaced over the video or a range (endSeconds: 30 to check the hook). Uses yt-dlp and ffmpeg, not the YouTube API: 0 quota units. Doesn't download the whole video."

- [ ] **Step 4: Run tests**
  Run: `dotnet build && dotnet test`
  Expected: all pass.

- [ ] **Step 5: Commit**
  `git commit -m "Add watch_video: frames via yt-dlp stream URL and ffmpeg"`

### Task 4: `get_video_comments`

**Files:**
- Create: `src/PersonalVidIQ.Application/DTOs/YouTube/CommentData.cs`, `src/PersonalVidIQ.Application/Options/CommentOptions.cs`
- Create: `src/PersonalVidIQ.Application/Research/QuestionHeuristic.cs`, `src/PersonalVidIQ.Application/Services/CommentService.cs`, `src/PersonalVidIQ.Application/DTOs/Analysis/CommentReport.cs`
- Modify: `IYouTubeDataClient.cs`, `YouTubeDataClient.cs`, `Infrastructure/YouTube/Models/ApiModels.cs`, `YouTubeOptions.cs` (quota cost), `tests/.../Services/Fakes.cs` (`FakeYouTube`)
- Create: `src/PersonalVidIQ.Mcp/Tools/CommentTools.cs`
- Test: `tests/PersonalVidIQ.UnitTests/YouTube/YouTubeDataClientTests.cs`, `tests/PersonalVidIQ.UnitTests/Research/QuestionHeuristicTests.cs`, `tests/PersonalVidIQ.UnitTests/Services/CommentServiceTests.cs`; fixtures `commentThreads-page1.json`, `commentThreads-page2.json`, `commentThreads-disabled-403.json`

**Interfaces:**
- Produces:
  - `record CommentData(string Id, string Text, long LikeCount, int ReplyCount, DateTimeOffset PublishedAtUtc, bool IsFromVideoOwner, IReadOnlyList<CommentData> Replies)`. No author name field.
  - `record CommentPage(IReadOnlyList<CommentData> Threads, string? NextPageToken)`
  - `IYouTubeDataClient.GetCommentThreadsAsync(string videoId, CommentOrder order, string? pageToken, CancellationToken ct) -> Task<CommentPage>` (`part=snippet,replies`, `maxResults=100`, `textFormat=plainText`; 1 unit). `enum CommentOrder { Relevance, Time }`. A 403 with reason `commentsDisabled` throws `YouTubeApiException(Other, ..., reason: "commentsDisabled")`.
  - `static bool QuestionHeuristic.IsQuestion(string text, IReadOnlyCollection<string> questionWords)`
  - `ICommentService.GetCommentsAsync(CommentQuery q, CancellationToken ct) -> Task<CommentReport>`; `record CommentQuery(IReadOnlyList<string> Videos, int MaxPerVideo, CommentOrder Order, bool IncludeReplies)`

- [ ] **Step 1: Write failing tests**
  - Client: `Maps_comment_threads_and_replies` (fixture page 1: 100 threads, the first with 2 replies, `IsFromVideoOwner` true when `authorChannelId` equals the video's channel id); `Records_one_unit_per_page`; `Comments_disabled_maps_reason`.
  - Heuristic: `"How did you edit this?"` → true; `"what camera do you use"` → true; `"Great video!"` → false; `"Whatever happens, keep going"` → false (whole-word match only).
  - Service:
    - `Stops_paging_at_maxPerVideo` (maxPerVideo 150 → 2 pages);
    - `Caps_total_at_300_including_replies_and_reports_what_was_cut`;
    - `Truncates_text_at_600_chars_and_marks_it`;
    - `Disabled_video_is_unavailable_others_return` (3 videos, the middle disabled; Review Focus 4);
    - `Rejects_more_than_10_videos` (`InvalidInput`);
    - the per-video summary contains `QuestionShare` and the top 10 by likes.

- [ ] **Step 2: Run them and see them fail**
  Run: `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*QuestionHeuristicTests" --filter-class "*CommentServiceTests" --filter-class "*YouTubeDataClientTests"`
  Expected: build errors.

- [ ] **Step 3: Implement.** `get_video_comments(videos, maxPerVideo = 40, order = "relevance", includeReplies = false)`, Title "Get video comments". Description: "Top comments for 1-10 videos (up to 100 each, 300 in total), with likes, reply counts and question-like comments flagged (a simple heuristic). Replies optional (up to 5 per comment). Not stored. 1 quota unit per 100 comments per video, plus 1 for the video lookup."

- [ ] **Step 4: Run tests**
  Run: `dotnet build && dotnet test`
  Expected: all pass.

- [ ] **Step 5: Commit**
  `git commit -m "Add get_video_comments via commentThreads.list"`

### Task 5: `get_video_change_history`

**Files:**
- Create: `src/PersonalVidIQ.Domain/Entities/VideoMetadataVersion.cs`, migration `AddVideoMetadataVersions`
- Create: `src/PersonalVidIQ.Application/Analytics/MetadataChangeDetector.cs`, `ChangeImpact.cs`
- Create: `src/PersonalVidIQ.Application/Interfaces/IThumbnailFetcher.cs`, `src/PersonalVidIQ.Infrastructure/YouTube/ThumbnailFetcher.cs`
- Create: `src/PersonalVidIQ.Application/Services/ChangeHistoryService.cs`, `src/PersonalVidIQ.Application/DTOs/Analysis/ChangeHistoryReport.cs`
- Modify: `VideoStore.cs` (write versions in `UpsertAsync`), `IVideoStore.cs` (`GetVersionsAsync`, `SetThumbnailHashAsync`), `CollectionService.cs` (thumbnail checks for tracked videos), `PersonalVidIQDbContext.cs`, `RetentionService.cs`, `RetentionResult`, DI files, `VideoTools.cs`
- Test: `tests/PersonalVidIQ.UnitTests/Analytics/MetadataChangeDetectorTests.cs`, `ChangeImpactTests.cs`, `tests/PersonalVidIQ.UnitTests/Services/ChangeHistoryServiceTests.cs`, `tests/PersonalVidIQ.IntegrationTests/Persistence/StoreTests.cs`, `CollectionServiceTests.cs`, `RetentionTests.cs`

**Interfaces:**
- Produces:
  - Entity `VideoMetadataVersion { long Id; long VideoId; string Title; string DescriptionHash; string TagsHash; string? ThumbnailUrl; string? ThumbnailHash; string? ThumbnailETag; DateTimeOffset CapturedAtUtc; }`
  - `[Flags] enum MetadataChange { None = 0, Title = 1, Description = 2, Tags = 4, Thumbnail = 8 }`; `static MetadataChange MetadataChangeDetector.Compare(VideoMetadataVersion? previous, VideoMetadataVersion current)` (thumbnail counts only when both hashes are non-null and differ, or the URL changes)
  - `static ChangeImpact.Calculate(IReadOnlyList<Observation> snapshots, DateTimeOffset changedAtUtc) -> (VelocityResult Before, VelocityResult After)` using `ViewVelocity.Calculate` on each side (low confidence and a note when either side has fewer than 2 snapshots)
  - `IThumbnailFetcher.FetchAsync(string url, string? etag, CancellationToken ct) -> Task<ThumbnailFetch>`; `record ThumbnailFetch(bool NotModified, string? Hash, string? ETag)`. SHA-256 hex of the bytes. Failures return `NotModified = true` and log; they never throw.
  - `IChangeHistoryService.GetHistoryAsync(string video, CancellationToken ct) -> Task<ChangeHistoryReport>`

- [ ] **Step 1: Write failing tests**
  - Detector: same fields → `None`; new title → `Title`; same URL and new hash → `Thumbnail`; previous hash null → not `Thumbnail`; description edit → `Description`.
  - ChangeImpact: snapshots at days 0, 1, 2 (before) and 3, 4 (after) give before and after velocities from each side; one snapshot after → `After` low confidence with a note.
  - Store integration: `UpsertAsync` twice with the same metadata → 1 version; with a changed title → 2 versions; first sight → 1 version.
  - Collection integration: tracked video, fake fetcher returns a new hash → a version with `ThumbnailHash` set; `NotModified` → no new version; untracked videos → fetcher not called.
  - Service: untracked/unstored video → report with Notes "no history yet; track it with track_video" and empty changes; a title change lists `Title` with old and new titles and before/after views/day.
  - Retention: versions older than `SnapshotRetentionDays` deleted.

- [ ] **Step 2: Run them and see them fail**
  Run: `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*MetadataChangeDetectorTests" --filter-class "*ChangeImpactTests" --filter-class "*ChangeHistoryServiceTests"`
  Expected: build errors.

- [ ] **Step 3: Implement.** In `VideoStore.UpsertAsync`, load each video's latest version, then add a new one when `Compare` isn't `None` or there's no version yet (carrying the previous thumbnail hash and ETag forward). In `CollectionService`, after the tracked-video batch, run the fetcher for each refreshed tracked video, at most 8 at a time, and call `SetThumbnailHashAsync`, which adds a version when the hash differs. Register `IThumbnailFetcher` with `AddHttpClient`. Migration: `dotnet ef migrations add AddVideoMetadataVersions ...`. Tool: `get_video_change_history(video)`, Title "Get title/thumbnail change history". Description: "Title, thumbnail, description and tag changes PersonalVidIQ has seen for a stored video (only since it was first stored, and at most 30 days back), with views/day before and after each title or thumbnail change. Thumbnail changes are only detected for tracked videos. No quota."

- [ ] **Step 4: Run tests**
  Run: `dotnet build && dotnet test`
  Expected: all pass.

- [ ] **Step 5: Commit**
  `git commit -m "Add video change history with thumbnail hashing"`

### Task 6: `estimate_earnings`

**Files:**
- Create: `src/PersonalVidIQ.Application/Options/EarningsOptions.cs`, `src/PersonalVidIQ.Application/Analytics/EarningsCalculator.cs`
- Create: `src/PersonalVidIQ.Application/Services/EarningsService.cs`, `src/PersonalVidIQ.Application/DTOs/Analysis/EarningsReport.cs`
- Modify: DI files, `appsettings.json`, `src/PersonalVidIQ.Mcp/Tools/ChannelTools.cs` (or a new `EarningsTools.cs`)
- Test: `tests/PersonalVidIQ.UnitTests/Analytics/EarningsCalculatorTests.cs`, `tests/PersonalVidIQ.UnitTests/Services/EarningsServiceTests.cs`

**Interfaces:**
- Produces:
  - `record RpmRange(double Low, double High, string Origin)` (Origin: `"config"` or `"given"`)
  - `static (CalculatedMetric Low, CalculatedMetric High) EarningsCalculator.ForViews(long views, RpmRange rpm)`; `static RpmRange EarningsCalculator.Blend(RpmRange longForm, RpmRange shorts, double shortsViewShare)` (linear blend of each bound)
  - `IEarningsService.EstimateAsync(EarningsQuery q, CancellationToken ct) -> Task<EarningsReport>`; `record EarningsQuery(string? Video, long? Views, string? Channel, double? RpmLow, double? RpmHigh, VideoFormat? Format)`

- [ ] **Step 1: Write failing tests**
  - Calculator: 1,000,000 views at RPM 1–5 → 1,000 and 5,000 USD; Blend with share 0.25 of long-form 1–5 and Shorts 0.02–0.10 → low 0.755, high 3.775; metrics have the unit `USD` and notes containing "not YouTube revenue data".
  - Service:
    - exactly one of video/views/channel, otherwise `InvalidInput`;
    - a Short video uses the Shorts RPM;
    - given rpm overrides config and `Origin == "given"`;
    - channel with fewer than 2 channel snapshots 24 h apart → unavailable metric with reason;
    - channel mix is view-weighted from stored videos (40 Shorts with 10% of views, 10 long-form with 90% → share 0.1);
    - fewer than 5 stored videos → live latest-50 fetch through `ChannelVideoLoader`, with a note stating the units used.

- [ ] **Step 2: Run them and see them fail**
  Run: `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*EarningsCalculatorTests" --filter-class "*EarningsServiceTests"`
  Expected: build errors.

- [ ] **Step 3: Implement.** `estimate_earnings(video?, views?, channel?, rpmLow?, rpmHigh?, format?)`, Title "Estimate earnings". Description: "Rough ad-revenue range (USD) from views × RPM assumptions: for a video (lifetime and per month), a raw view count, or a channel's last-30-days view growth from stored snapshots. Default RPM: long-form 1-5, Shorts 0.02-0.10 per 1,000 views (configurable or per call). An estimate, not YouTube revenue data. 0-1 quota units (about 3 for a channel with little stored data)."

- [ ] **Step 4: Run tests**
  Run: `dotnet build && dotnet test`
  Expected: all pass.

- [ ] **Step 5: Commit**
  `git commit -m "Add estimate_earnings"`

### Task 7: `find_similar_channels`

**Files:**
- Create: `src/PersonalVidIQ.Application/Research/SimilarChannelRanker.cs`, `src/PersonalVidIQ.Application/Services/SimilarChannelService.cs`, `src/PersonalVidIQ.Application/DTOs/Analysis/SimilarChannelsReport.cs`
- Modify: `IYouTubeDataClient.cs`, `YouTubeDataClient.cs`, `ApiModels.cs`, `YouTubeOptions.cs` (quota cost), `ISearchCache.cs` + `PostgresSearchCache.cs` (`ListRecentAsync`), `IResearchDataStore.cs` + `ResearchDataStore.cs` if needed, `Fakes.cs`, `ChannelTools.cs`
- Test: `tests/PersonalVidIQ.UnitTests/Research/SimilarChannelRankerTests.cs`, `tests/PersonalVidIQ.UnitTests/Services/SimilarChannelServiceTests.cs`, `YouTubeDataClientTests.cs`; fixture `channelSections-featured.json`

**Interfaces:**
- Consumes: `TermExtractor` and the term ranking used by `get_keyword_ideas`; `IYouTubeDataClient.SearchVideosAsync`, `GetChannelsAsync`.
- Produces:
  - `IYouTubeDataClient.GetFeaturedChannelIdsAsync(string channelId, CancellationToken ct) -> Task<IReadOnlyList<string>>` (`channelSections.list?part=contentDetails`, collects `contentDetails.channels`; 1 unit)
  - `ISearchCache.ListRecentAsync(CancellationToken ct) -> Task<IReadOnlyList<SearchResult>>` (unexpired entries)
  - `enum SimilarSignal { Featured, CachedSearch, SharedKeywords, KeywordSearch }`; `record Candidate(string ChannelId, IReadOnlyDictionary<SimilarSignal, int> Counts)`; `static IReadOnlyList<Candidate> SimilarChannelRanker.Rank(IEnumerable<(string ChannelId, SimilarSignal Signal)> hits, string targetChannelId, int max)`. Order: distinct signal count desc, then the highest single count desc, then channel id.
  - `ISimilarChannelService.FindAsync(SimilarChannelsQuery q, CancellationToken ct)`; `record SimilarChannelsQuery(string Channel, int MaxResults, int SearchKeywords)`

- [ ] **Step 1: Write failing tests**
  - Ranker: a channel found by 2 signals outranks one found 5 times by 1 signal; the target channel is excluded; `max` is respected.
  - Client: fixture maps 3 featured channel ids; 1 unit recorded; a channel with no sections → empty list.
  - Service:
    - with `SearchKeywords = 0`, `FakeYouTube.Calls` shows no search;
    - with 1, exactly one search, using the target's top keyword;
    - `SearchKeywords > 2` → `InvalidInput`;
    - every result lists its signals and subscriber count from one `channels.list` batch;
    - nothing found → Notes suggest `searchKeywords: 1`;
    - the cached-search signal counts channels sharing a cached result set with the target's videos.

- [ ] **Step 2: Run them and see them fail**
  Run: `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*SimilarChannelRankerTests" --filter-class "*SimilarChannelServiceTests"`
  Expected: build errors.

- [ ] **Step 3: Implement.** `find_similar_channels(channel, maxResults = 10, searchKeywords = 0)`, Title "Find similar channels". Description: "Channels related to a channel, with the evidence for each: channels it features, channels that show up alongside it in recent searches, stored channels sharing its keywords, and (optional) a search of its top keywords. About 3 quota units; searchKeywords (0-2) adds 100 units each."

- [ ] **Step 4: Run tests**
  Run: `dotnet build && dotnet test`
  Expected: all pass.

- [ ] **Step 5: Commit**
  `git commit -m "Add find_similar_channels"`

### Task 8: Server wiring check, live test, docs and publish

**Files:**
- Modify: `tests/PersonalVidIQ.IntegrationTests/Mcp/StdioServerTests.cs`
- Create: `tests/PersonalVidIQ.IntegrationTests/Media/LiveMediaTests.cs`
- Modify: `CLAUDE.md`, `DECISIONS.md`, `README.md`

- [ ] **Step 1: Write tests**
  - `Server_lists_all_26_tools`: tool count is 26, and the names include all six new tools.
  - `LiveMediaTests` (skipped unless `PERSONALVIDIQ_LIVE_MEDIA=1`): a transcript for a known long-lived public video with captions returns non-empty text; `watch_video` with 4 frames returns 4 JPEGs, each starting with bytes `FF D8`.

- [ ] **Step 2: Run tests**
  Run: `dotnet test`, then `PERSONALVIDIQ_LIVE_MEDIA=1 dotnet test --project tests/PersonalVidIQ.IntegrationTests --filter-class "*LiveMediaTests"`
  Expected: all pass; the live run takes under 2 minutes.

- [ ] **Step 3: Update docs**
  - `DECISIONS.md`:
    - decision #12: "Transcripts and video frames use yt-dlp (user, 2026-11-27): 'vidiq does it with no issue so all good, add them in'. Everything else stays on the official API."
    - a "Milestone 7 notes" section summarising the spec's calls: track selection, size limits, 7-day transcript cache, thumbnail hashing, RPM defaults, view-weighted blend, no author names, temp cleanup.
  - `CLAUDE.md`:
    - reword the "No scraping" rule to name the yt-dlp exception for transcripts and frames only;
    - add Milestone 7 to Status;
    - add the six tools to the tool list;
    - add yt-dlp/ffmpeg to Environment.
  - `README.md`: add `brew install yt-dlp ffmpeg` to setup, and "if transcripts stop working, run `brew upgrade yt-dlp`".

- [ ] **Step 4: Commit**
  `git commit -m "Milestone 7: docs, tool count, live media test"`

- [ ] **Step 5: Publish and verify from Claude**
  - Run: `dotnet publish src/PersonalVidIQ.Host -c Release -o ~/.local/share/personalvidiq`.
  - In a new Claude Code session, call `get_status` (it should show both media tools found) and `get_video_transcript` on one public video.
  - Tell the user to restart Claude Desktop for chats.
