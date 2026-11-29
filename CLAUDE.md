# PersonalVidIQ

A private, local-only YouTube research tool for **any channel in any niche**, whether Shorts, long-form or both. Its job is to give the user **reliable, clearly sourced data so they can make informed decisions about their channel**. Claude (Desktop/Code) is the only client, through a **local stdio MCP server**. Nothing runs online: no HTTP endpoint, tunnel or ChatGPT. The one sign-in is a local Google sign-in for the user's own channels (`personalvidiq auth`), with nothing exposed online.

Reliability comes before cleverness. Every number says where it came from, how it was worked out, and how far to trust it. When the data can't support an answer, the tool says "unavailable" and why. Never hard-code anything niche-specific (topics, keywords, channel lists, thresholds tuned to one genre); keep it configurable. Test fixtures happen to use football sample data, and that's all it is.

## Sources of truth

1. **[DECISIONS.md](DECISIONS.md)**: every settled decision. Read it before changing scope or behaviour.
2. The Notion brief "Personal vidIQ Alternative — Implementation Brief" (`411bce3163cf81738d0bc965debedf67`). ChatGPT wrote it, so read every "ChatGPT" in it as "Claude". Where it disagrees with DECISIONS.md, DECISIONS.md wins. Don't edit Notion without asking.
3. [README.md](README.md): setup, and how to connect Claude.

When a new decision is made with the user, add it to DECISIONS.md in the same change.

## Status

- [x] Milestone 0: solution, stdio host, `get_status` tool, Postgres, tests
- [x] Milestone 1: YouTube Data API client (search, channels, videos, uploads playlist, quota ledger, search cap and cache, retries)
- [x] Milestone 2: EF Core entities, migrations, stores, idempotent snapshots, 30-day purge, Postgres quota ledger and search cache
- [x] Milestone 3: analytics (velocity, lifetime views/day, engagement rates, outlier scoring, video/channel comparison services)
- [x] Milestone 4: 14 MCP tools (search, channel/video lookups, analysis, outliers, comparisons, tracking, status); registered with Claude Code
- [x] Milestone 5: `refresh_tracked` tool + `collect` command (on demand, due rules, new-upload pickup, quota budget, run log)
- [x] Milestone 6: research features: `research_keyword`, `get_keyword_ideas`, `discover_trends`, `get_recent_uploads`, `get_video_idea_evidence` (no autocomplete, no search volume)
- [x] Milestone 7: `get_video_comments`, `get_video_change_history`, `estimate_earnings`, `find_similar_channels`, `get_video_transcript`, `watch_video` (transcripts and frames through yt-dlp/ffmpeg)
- [x] Milestone 8: own-channel analytics through a local Google sign-in: `personalvidiq auth`, `get_my_videos`, `analyze_my_video`, `compare_my_videos`, `get_my_channel_analytics`, `import_studio_export`; `refresh_tracked` also records connected channels' uploads

Update this list when a milestone lands.

## Commands

```bash
dotnet build                                          # warnings are errors
dotnet test                                           # Microsoft.Testing.Platform (set in global.json)
dotnet run --project src/PersonalVidIQ.Host -- status # setup/health report
dotnet run --project src/PersonalVidIQ.Host -- migrate
dotnet run --project src/PersonalVidIQ.Host -- purge
dotnet run --project src/PersonalVidIQ.Host -- collect [--force] [--dry-run]
dotnet run --project src/PersonalVidIQ.Host -- auth [--renew | --list | --remove @handle | --default @handle]
dotnet run --project src/PersonalVidIQ.Host -- export-tracked [path]  # tracked IDs to iCloud Drive by default
dotnet run --project src/PersonalVidIQ.Host -- import-tracked [path]  # adds what's missing, never untracks
dotnet ef migrations add <Name> --project src/PersonalVidIQ.Infrastructure --output-dir Persistence/Migrations
```

The `mcp` command applies pending migrations and runs the purge at startup (`Database:AutoMigrate`). A test fails if the model changes without a migration.

Integration tests need local Postgres (`brew services start postgresql@17`) and the `personalvidiq_test` database. The live YouTube test is skipped unless `PERSONALVIDIQ_YOUTUBE_API_KEY` is set (about 3 units, no search).

## Rules that are easy to break

- **stdout belongs to the MCP protocol.** Never `Console.WriteLine` in the `mcp` path. Logs go to stderr only.
- **30-day limit:** YouTube API Developer Policies III.E.4 say non-authorized statistics (views, likes, subscribers) may not be stored for more than 30 days. Snapshots get purged, and `SnapshotRetentionDays` is capped at 30. Don't add long-term history.
- **Label every metric** with `MetricSource`: YouTube API, calculated by PersonalVidIQ, third-party estimate, or unavailable. Calculated numbers must say they're not YouTube metrics (policy III.E.4.h). Never invent search volume, CTR, impressions, retention or history that wasn't collected.
- **Quota:** `search.list` costs 100 units, while `videos.list`, `channels.list`, `playlistItems.list`, `commentThreads.list` and `channelSections.list` cost 1. Channel videos come from the uploads playlist, never search. Batch video IDs 50 at a time. Search has a daily cap and a 24 h cache.
- **Shorts are 180 s or less** (configurable). Never mix Shorts and long-form in one outlier cohort.
- **No scraping** and no undocumented endpoints, including YouTube autocomplete. The one exception is yt-dlp for transcripts and video frames only (`get_video_transcript`, `watch_video`), by the user's decision on 2026-11-27 (DECISIONS.md #12). Everything else uses the official API.
- **$0/month.** No paid APIs or services, and no OpenAI or Anthropic API calls from the app. Ask before adding any dependency that costs money, and before installing software.
- **Keep secrets out of the repo.** The API key lives in .NET user secrets (`YouTube:ApiKey`), and so do the OAuth client ID and secret (`YouTubeOAuth:ClientId`, `YouTubeOAuth:ClientSecret`). Never log keys or connection strings.
- **Sign-in tokens live only in the macOS Keychain** (service `PersonalVidIQ.YouTubeOAuth`, account = channel ID). Never write a token to disk, the database, logs, exceptions, tool output or stdout. Records holding a token override `ToString`.
- **Calculated numbers from own-channel Analytics** are `CalculatedMetric` too; Analytics values stay plain and are labelled "YouTube Analytics (your channel)". Analytics calls are recorded in the ledger at 0 units (`youtubeAnalytics.reports`); they have their own quota.

## MCP tools

`get_status`, `search_youtube`, `get_channel`, `get_channel_videos`, `get_video`, `analyze_video`, `compare_videos`, `compare_channels`, `find_outliers`, `track_channel`, `untrack_channel`, `track_video`, `untrack_video`, `list_tracked`, `refresh_tracked`, `research_keyword`, `get_keyword_ideas`, `discover_trends`, `get_recent_uploads`, `get_video_idea_evidence`, `get_video_comments`, `get_video_change_history`, `estimate_earnings`, `find_similar_channels`, `get_video_transcript`, `watch_video`, `get_my_videos`, `analyze_my_video`, `compare_my_videos`, `get_my_channel_analytics`, `import_studio_export` (31).

- **Tool classes** (`src/PersonalVidIQ.Mcp/Tools`) only parse parameters and call a service through `ToolGuard.Run`, which turns `YouTubeApiException` into a readable `McpException`.
- **Enums** serialize as snake_case strings.
- **Every tool description** states its quota cost.
- **Integration tests** start the real server over stdio, pointed at a closed port so they never reach YouTube. The exception is the key-gated live round trip.

## Architecture

The layers are Domain → Application → Infrastructure, with Mcp and Host on top.

- **Analytics** are pure, deterministic functions in `Application/Analytics`, with unit tests. Every calculated number is a `CalculatedMetric` carrying its formula, window, sample size, confidence and notes.
- **Research** (`Application/Research`) works over stored data at no quota cost. Keyword performance is the median channel-relative ratio (the outlier ratio), so channels of any size and format compare fairly. The stop words are generic only (English function words, YouTube boilerplate), with niche or language additions going through `Research:ExtraStopWords`. The app never writes ideas itself: it returns evidence and Claude proposes the ideas.
- **Business logic** lives in Application services. MCP tool classes stay thin: validate inputs, call a service, return a DTO.
- **Services** use typed DTOs, take a `CancellationToken` everywhere, and get time from `TimeProvider`.
- **Package versions** are managed centrally in `Directory.Packages.props`. Don't put versions in csproj files. Keep every EF Core package on the same patch version.
- **Persistence**: stores are singletons that use `IDbContextFactory`, with one short-lived context per call. Tables and columns are snake_case. Stats only ever live in snapshot tables, never on `Video` or `Channel`.
- **Tests** are xUnit v3. Unit tests never hit the network or the database. YouTube is mocked at the HTTP level with saved fixtures.

## Environment

- macOS, Apple silicon, with .NET 10 SDK and PostgreSQL 17 from Homebrew. Docker isn't installed and isn't used.
- `yt-dlp`, `ffmpeg` and Deno (yt-dlp needs it for YouTube) are installed with Homebrew in `/opt/homebrew/bin`. They're used only by `get_video_transcript` and `watch_video`, and the paths are configurable under `Media`. If transcripts break, run `brew upgrade yt-dlp`. The live media test runs only with `PERSONALVIDIQ_LIVE_MEDIA=1`.
- **Two Macs:** each has its own install and database. They share only the tracked list (channel and video IDs) through `~/Library/Mobile Documents/com~apple~CloudDocs/PersonalVidIQ/tracked.json` with `export-tracked` / `import-tracked` (DECISIONS.md #14). History and sign-ins are per Mac.
- **Own-channel sign-in:** the Google Cloud project's OAuth consent screen is in **Testing**, so Google cancels each channel's sign-in after 7 days (`YouTubeOAuth:RefreshTokenLifetimeDays`). Run `personalvidiq auth --renew` weekly; `get_status` warns a day ahead. Connected channels (no tokens) are in the `connected_channels` table; the default channel is stored there, never in tracked config. The live own-channel test runs only with `PERSONALVIDIQ_LIVE_OAUTH=1`.
- Registered with Claude Code at user scope (`claude mcp get personalvidiq`) and with Claude Desktop chats (`~/Library/Application Support/Claude/claude_desktop_config.json`). Both run the published copy: `/opt/homebrew/bin/dotnet ~/.local/share/personalvidiq/personalvidiq.dll mcp`. After code changes, re-publish (`dotnet publish src/PersonalVidIQ.Host -c Release -o ~/.local/share/personalvidiq`) and start a new Claude session (restart Claude Desktop for chats).
- **Claude Desktop rewrites `claude_desktop_config.json` when it quits**, so edits made while it's open are lost. To (re)connect Desktop chats: quit Desktop (Cmd+Q), run `scripts/connect-claude-desktop.sh` from Terminal.app (it refuses while Desktop is running), then reopen. Verified working 2026-11-08. Desktop chats also see the paid official "vidIQ for Claude" connector; ask for "personalvidiq" by name.
- Git remote: public repo https://github.com/amahdavid/PersonalVidIQ (`origin`, branch `main`). GitHub CLI is logged in as `amahdavid`. Ask before pushing. The repo is public, so never commit secrets, real channel data or exported snapshots.
