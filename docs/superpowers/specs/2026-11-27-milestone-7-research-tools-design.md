# Milestone 7: comments, change history, earnings, similar channels, transcripts and video watch

Design, 2026-11-27. Agreed with the user in conversation; points marked **(my call)** were filled in by Claude and are open to correction.

## Intent

The user pays for vidIQ's hosted MCP, which charges credits for most research tools. PersonalVidIQ already covers the core research (search, outliers, keywords, trends, channel and video stats). This milestone fills the remaining gaps that don't need OAuth, so the user can do the same research for $0 from Claude, locally.

Success: from a Claude chat, the user can read a video's transcript, see frames from it, pull and skim its comments, see when a competitor changed a title or thumbnail and what happened to views afterwards, get a rough earnings range, and find channels similar to one they name, all through `personalvidiq` and not the paid connector.

## Goals

Six new MCP tools:

| Tool | What it does | Data source | Quota |
|---|---|---|---|
| `get_video_comments` | Top comments (and optionally replies) for 1–10 videos, with question-like comments flagged | YouTube Data API `commentThreads.list` | 1 unit per page of up to 100 threads |
| `get_video_change_history` | Title, thumbnail and description changes of a stored video over the retention window, with views/day before and after each change | Stored data | 0 |
| `estimate_earnings` | Rough revenue range for a video, a raw view count, or a channel's recent view growth, from RPM assumptions | Calculated | 0–1 |
| `find_similar_channels` | Channels related to a given channel, each with the evidence for why | `channelSections.list`, `channels.list`, cached searches, optional search | about 2–3 units; +100 per opt-in search |
| `get_video_transcript` | A video's captions (manual preferred, else auto-generated) as timestamped text | yt-dlp | 0 |
| `watch_video` | 4–20 still frames from a video (or a time range of it) returned to Claude as images, with timestamps and the transcript lines around each frame | yt-dlp + ffmpeg | 0 |

## Non-goals

- Anything that needs OAuth: the user's own private analytics (retention, CTR, traffic sources, subscriber insights), listing own private videos, updating titles/thumbnails. Deferred until the user sets up OAuth.
- Instagram and TikTok research.
- Search volume, title/thumbnail scoring, or anything else that needs vidIQ's proprietary data or models.
- Writing content inside the app (titles, comment replies, summaries). The app returns evidence; Claude writes. This keeps the existing "no LLM API" rule.
- Media production and social publishing.

## Anti-goals (would make this a failure even if it works)

- Any of the 20 existing tools starts depending on yt-dlp or ffmpeg. If those programs are missing or broken, only `get_video_transcript` and `watch_video` fail, with a clear message; everything else keeps working.
- Anything written to stdout on the `mcp` path (it would corrupt the protocol), including yt-dlp or ffmpeg output.
- Breaking the 30-day storage rule, or storing comment text, transcripts or frames longer than the retention window.
- Costs money, or adds a paid dependency.
- Leaving downloaded video files behind on disk.
- Shell injection through a user-supplied video id or URL.

## Constraints

- All the rules in `CLAUDE.md` still hold, with one change the user decided on 2026-11-27: **transcripts and video frames may use yt-dlp**, which reads YouTube's player data rather than the official API. In the user's words: "vidiq does it with no issue so all good, add them in". Every other feature stays on the official API, and the "no scraping" rule in `CLAUDE.md` is reworded to name this single exception. Record it as decision #12 in `DECISIONS.md`.
- yt-dlp 2026.10.21 and ffmpeg are already installed with Homebrew at `/opt/homebrew/bin`. Nothing new is installed.
- Claude Desktop launches the server with a minimal `PATH`, so the binaries must be found by configured absolute path, not by relying on `PATH`.
- Layers stay as they are: tool classes thin, logic in Application services, process and HTTP work in Infrastructure, pure functions unit-tested.
- New YouTube endpoints get entries in `YouTube:QuotaCosts`: `commentThreads.list` = 1, `channelSections.list` = 1.

## Approaches considered (transcripts and video watch)

1. **Run yt-dlp and ffmpeg as child processes. Chosen by the user.** yt-dlp fetches caption tracks without downloading the video, and gives a stream URL for frames; ffmpeg grabs single frames by seeking into that stream. When YouTube changes things, `brew upgrade yt-dlp` usually fixes it. Cost: depends on two external programs.
2. **Fetch YouTube's caption tracks natively in C#** (what youtubetotranscript.com and youtube-transcript-api do). No external program for transcripts, but the project would own a fragile scraper that breaks when YouTube changes its pages, and `watch_video` would still need yt-dlp. Rejected.
3. **Python youtube-transcript-api in a subprocess.** Adds a Python environment for one feature, and `watch_video` still needs yt-dlp. Rejected.

The other four tools each had one sensible approach on the official API, so no alternatives were weighed.

## Design

### Shared: media tooling (Infrastructure)

- **Interface** `IMediaToolRunner` (Application) with `GetCaptionsAsync` and `GetFramesAsync`; implementation `YtDlpMediaRunner` (Infrastructure).
- **Options** `Media` section **(my call on names and defaults)**: `YtDlpPath` (default `/opt/homebrew/bin/yt-dlp`), `FfmpegPath` (default `/opt/homebrew/bin/ffmpeg`), `TranscriptTimeoutSeconds` (60), `WatchTimeoutSeconds` (180), `MaxFrames` (20), `FrameWidth` (640), `MaxTranscriptChars` (60,000), `PreferredCaptionLanguages` (`["en"]`, config, not hard-coded per niche).
- **Process safety**: start with `ProcessStartInfo.ArgumentList` (never a shell string). The video id is parsed with the existing `YouTubeInput` parser and must match `^[A-Za-z0-9_-]{11}$` before it reaches any argument. Always pass a canonical `https://www.youtube.com/watch?v=<id>` URL, never the user's raw string. Capture stdout and stderr into buffers; nothing is forwarded to the host's stdout. Kill the process tree on timeout or cancellation.
- **Temp files**: each call gets its own folder under `Path.GetTempPath()/personalvidiq/<guid>`, deleted in `finally`. At server startup, call folders in the `personalvidiq` temp folder that are more than 1 hour old are deleted, to catch leftovers from crashes. Newer folders are left alone, because Claude Code and Claude Desktop can each run a server at the same time **(my call)**.
- **Deno**: current yt-dlp needs Deno (installed with it by Homebrew) for YouTube. Desktop's minimal `PATH` won't find it, so the runner sets the child process's `PATH` to include the folders of the configured binaries plus `/opt/homebrew/bin` **(my call)**.
- **Errors**: new `YouTubeErrorKind` values (or a parallel `MediaErrorKind`, builder's choice) for *Media tool missing* (path doesn't exist; message says `brew install yt-dlp ffmpeg`), *Media tool failed* (non-zero exit; message includes the last few stderr lines and suggests `brew upgrade yt-dlp`), *No captions* and *Video unavailable* (private, age-restricted, members-only, live). `ToolGuard` maps them to readable tool errors.
- **Status**: `get_status` reports whether each binary exists, its version (`yt-dlp --version`, `ffmpeg -version` first line), and lists a problem if either is missing. Run only when `get_status` is called, not at startup.
- **Source label**: transcript and frame output carries `source: "yt-dlp (reads YouTube's player data; not the YouTube Data API)"`. No new `MetricSource` value is needed, because these aren't metrics.

### `get_video_transcript`

- Inputs: `video` (id or URL), `language` (optional; default from `PreferredCaptionLanguages`, then whatever exists), `timestamps` (default true), `startSeconds` / `endSeconds` (optional range).
- yt-dlp: first read the info JSON (`--skip-download -J`) to list tracks, then download only the chosen track with `--sub-langs <exact code> --sub-format json3`.
- **Track selection (my call; reliability over coverage):** machine-translated tracks are never used. The info JSON's `automatic_captions` contains both the original-language auto track and translations of it; only the auto track whose language is the video's original language counts. Order:
  1. manual track in the requested language;
  2. auto-generated track in the requested language, only if that is the video's original language;
  3. manual track in any language;
  4. auto-generated track in the video's original language.
  
  Report the language and `kind` (`manual` / `auto_generated`) used, and list the other languages available. If the result isn't in the requested language, say so plainly; Claude can translate it.
- **Size limit (my call):** a result carries at most `Media:MaxTranscriptChars` (default 60,000 characters, about 15k tokens, under Claude Code's ~25k-token tool-result limit). If the range holds more, the text stops at the last whole paragraph, with `truncated: true` and `continueFromSeconds`, so Claude can call again with `startSeconds` set to that value.
- Parse json3 into segments (start seconds, duration, text) with a pure, unit-tested parser: strip the `\n` and empty "append" events auto-captions produce, and de-duplicate repeated rolling lines.
- Output: language, `kind` (`manual` / `auto_generated`), video duration, word count, and the text. With `timestamps`, text is grouped into paragraphs of about 30 s, each prefixed `[mm:ss]` **(my call: keeps long transcripts readable and short enough for Claude)**. Segments are not returned raw.
- Storage **(my call)**: cache the parsed transcript in a new `transcripts` table (video id, language, kind, text, fetched at) for 7 days, purged by the retention job, so repeat requests and `watch_video` don't re-run yt-dlp. Never kept past `SnapshotRetentionDays`.
- Auto-captions note in the output: "auto-generated captions can mishear names and terms".

### `watch_video`

- Inputs: `video`, `frames` (4–20, default 10), `startSeconds`, `endSeconds` (optional; default the whole video). A "hook" check is just `endSeconds: 30`.
- Steps: get the video duration from the existing `videos.list` path (1 unit) or yt-dlp's info JSON. Choose evenly spaced timestamps in the range, skipping the first and last 1% of a whole-video run (fades, end screens). Get a stream URL with `yt-dlp -g -f "bv*[height<=480][ext=mp4]/bv*[height<=480]/w"`. For each timestamp, `ffmpeg -ss <t> -i <url> -frames:v 1 -vf scale=<FrameWidth>:-2 -q:v 4 <tmp>/f<n>.jpg`, up to 4 in parallel. No full download.
- Fallback **(my call)**: if seeking the stream URL fails (some formats are split into fragments), download the lowest-quality video-only format to the temp folder, extract frames from the file, then delete it.
- Output: a text block (video title, timestamps, the transcript paragraph overlapping each frame when a transcript is cached or cheaply fetchable, and the source label), followed by one image block per frame (JPEG, base64), via the MCP C# SDK's image content type.
- Live, upcoming, members-only and age-restricted videos return *Video unavailable* with the reason.

### `get_video_comments`

- Inputs: `videos` (1–10 ids or URLs), `maxPerVideo` (1–100, default 40), `order` (`relevance` default, or `time`), `includeReplies` (default false).
- **Size limit (my call):** each comment's text is cut at 600 characters (marked `textTruncated`), and the whole result stops at `Comments:MaxTotalComments` (default 300, counting replies). When the cap cuts videos short, the output says which ones and how many were left out, so Claude can ask for fewer videos at a time.
- Calls `commentThreads.list?part=snippet,replies&videoId=…&order=…&maxResults=100&textFormat=plainText`, paging until `maxPerVideo` threads. 1 unit per page. With replies on, uses the replies embedded in the thread (up to 5 per thread); no extra `comments.list` calls **(my call, keeps it at 1 unit per page)**.
- Per comment: text, like count, reply count, published time, whether it's from the video's own channel. Author display names are omitted **(my call: Claude doesn't need them for research, and it keeps personal data out of the output)**.
- `isQuestion` flag from a pure heuristic: contains `?`, or starts with a configurable list of question words (`Comments:QuestionWords`, English defaults). Labelled as a heuristic.
- Per video summary: comment count from the API (from `videos.list` stats), how many were fetched, share flagged as questions, and the top 10 by likes.
- Comments disabled → that video is reported as unavailable with the reason; the other videos still return.
- Not stored. Fetched live each call.

### `get_video_change_history`

- New table `video_metadata_versions`: video id, title, description hash (SHA-256 of the description), tags hash, thumbnail content hash, thumbnail URL, captured at. Purged after `SnapshotRetentionDays`.
- Written whenever `VideoStore` saves metadata (refresh, tracking, analysis lookups) and any of those fields differ from the latest version, or no version exists yet.
- Thumbnails: the URL YouTube returns usually stays the same when the image changes, so change detection hashes the image. During `refresh_tracked`, for tracked videos only, send a conditional GET for the stored thumbnail URL with the last `ETag`; hash the bytes only when it returns new content **(my call)**. Thumbnail fetching is done by Infrastructure with the existing `HttpClient` setup, and failures never fail the refresh.
- Tool input: `video`. Output: each version in time order with what changed (`title`, `thumbnail`, `description`, `tags`); for title and thumbnail changes, views/day over the snapshots before and after the change (using the existing velocity function), labelled calculated and low confidence when fewer than 2 snapshots sit on either side. A note that history only exists from when PersonalVidIQ first stored the video, and only within the retention window.
- No quota: works from stored data only. A video that isn't stored returns "no history yet; track it with `track_video`".

### `estimate_earnings`

- Inputs: exactly one of `video`, `views`, or `channel`; optional `rpmLow`, `rpmHigh` (USD per 1,000 views); optional `format` when only `views` is given.
- RPM defaults come from config `Earnings` **(my call on values; generic, not niche-tuned)**: long-form 1.00–5.00 USD, Shorts 0.02–0.10 USD per 1,000 views. The user can override per call or in config.
- `video`: lifetime views (1 unit via `videos.list`) × RPM range, and per-month from lifetime views/day × 30.
- `channel`: total-views growth per day from stored channel snapshots × 30 × RPM; unavailable (with reason) when there are fewer than 2 channel snapshots at least 24 h apart. Blends the two RPM ranges by **share of views** (not video count) between Shorts and long-form across the channel's stored videos' latest snapshots, which costs no quota **(my call)**. If fewer than 5 videos are stored, it falls back to a live latest-50 fetch (about 2–3 units, stated in the tool description and output). The output names the mix used.
- Output is a `CalculatedMetric` range (low and high), with the formula, the RPM used and where it came from, and notes: not all views are monetised; the channel may not be in the Partner Programme; RPM varies a lot by audience country and niche; this is not YouTube revenue data.

### `find_similar_channels`

- Inputs: `channel`, `maxResults` (1–25, default 10), `searchKeywords` (0–2, default 0: how many of the channel's top title keywords to run through `search_youtube`, 100 units each).
- Signals, each recorded as evidence on the result:
  1. **Featured channels**: `channelSections.list?part=contentDetails&channelId=…` (1 unit), channels listed in its sections.
  2. **Cached search co-occurrence**: channels that appear in the same cached search results (from the last 24 h) as the target channel's videos. Zero quota; often empty, and the output says so.
  3. **Stored research co-occurrence**: channels whose stored videos share 3+ keywords with the target channel's top keywords (reusing `TermExtractor`). Zero quota.
  4. **Opt-in keyword search**: if `searchKeywords` > 0, search the channel's top keywords (chosen with the existing term ranking) and collect other channels in the results.
- Then one `channels.list` batch (1 unit) for subscriber count, video count and total views of the candidates.
- Ranking: number of distinct signals, then the count within the strongest signal. Each result lists which signals found it. The target channel is excluded.
- If the channel has no featured sections and nothing else is stored, the output says so and suggests `searchKeywords: 1`.

### Docs and config

- `DECISIONS.md`: decision #12 (yt-dlp exception, user's words) and a "Milestone 7 notes" section covering the calls above.
- `CLAUDE.md`: reword the "no scraping" rule to state the exception; add the six tools to the tool list; add Milestone 7 to Status; add yt-dlp/ffmpeg to Environment.
- `README.md`: `brew install yt-dlp ffmpeg` in setup, and "if transcripts stop working, run `brew upgrade yt-dlp`".
- `appsettings.json`: `Media`, `Earnings`, `Comments` sections and the two new quota costs.
- After merging: re-publish to `~/.local/share/personalvidiq` and restart Claude Desktop, as for earlier milestones.

### Testing

- Unit (no network, no database, no processes): json3 parser and paragraph grouping, caption-track selection, frame timestamp selection, question heuristic, change detection between versions, before/after velocity around a change, earnings maths and RPM blending, similar-channel ranking. YouTube calls mocked with saved fixtures for `commentThreads.list` (normal, replies, comments-disabled 403) and `channelSections.list`. `IMediaToolRunner` faked; the runner's argument building tested to prove the id is validated and never shell-interpreted.
- Integration: the stdio server lists 26 tools; the `video_metadata_versions` and `transcripts` tables migrate and get purged; a model-without-migration test still guards schema changes.
- Live, gated: a yt-dlp transcript and 2-frame watch on a known public video, skipped unless `PERSONALVIDIQ_LIVE_MEDIA=1`.

## Left to the builder

- Exact DTO shapes and names, error-kind naming, and file placement within the existing layer conventions.
- Whether yt-dlp's info JSON or `--print` is the cleaner way to read the caption track list.
- Parallelism limits and exact ffmpeg flags, as long as frames come back within the timeout.
- Splitting the work into commits and plan tasks.
