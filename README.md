# PersonalVidIQ

A private, local-only YouTube research tool that Claude (Desktop or Code) uses through a local
stdio MCP server. Public YouTube Data API data, PostgreSQL on this Mac, $0/month.

Scope and every settled decision: [DECISIONS.md](DECISIONS.md). The original brief is in Notion
("Personal vidIQ Alternative — Implementation Brief"); where they differ, DECISIONS.md wins.

## Layout

| Project | Role |
|---|---|
| `src/PersonalVidIQ.Domain` | Entities, enums (`MetricSource`). No dependencies. |
| `src/PersonalVidIQ.Application` | Service interfaces, DTOs, options, analytics. Business logic lives here. |
| `src/PersonalVidIQ.Infrastructure` | YouTube client, EF Core/PostgreSQL, implementations of the interfaces. |
| `src/PersonalVidIQ.Mcp` | Thin MCP tool classes that call application services. |
| `src/PersonalVidIQ.Host` | The `personalvidiq` executable: `mcp` (stdio server) and `status`. |
| `tests/PersonalVidIQ.UnitTests` | Fast tests, no network or database. |
| `tests/PersonalVidIQ.IntegrationTests` | Real local PostgreSQL, and the real server over stdio. |

## One-time setup

```bash
brew install dotnet postgresql@17 yt-dlp ffmpeg
brew services start postgresql@17
createdb personalvidiq
createdb personalvidiq_test
```

yt-dlp and ffmpeg are used only by `get_video_transcript` and `watch_video`. If transcripts stop working, run `brew upgrade yt-dlp`.

Add your YouTube Data API key (Google Cloud console → APIs & Services → enable "YouTube Data API v3" → Credentials → API key).
It is stored in .NET user secrets, outside this folder:

```bash
dotnet user-secrets set "YouTube:ApiKey" "<key>" --project src/PersonalVidIQ.Host
```

Create the tables (the MCP server also does this on startup):

```bash
dotnet run --project src/PersonalVidIQ.Host -- migrate
```

Check everything:

```bash
dotnet run --project src/PersonalVidIQ.Host -- status
```

## Build and test

```bash
dotnet build
dotnet test
```

Integration tests use the `personalvidiq_test` database (override with `PERSONALVIDIQ_TEST_DB`).
The live YouTube test runs only when `PERSONALVIDIQ_YOUTUBE_API_KEY` is set; it costs about 3 quota units.
The live media test (real yt-dlp and ffmpeg against a public video) runs only when `PERSONALVIDIQ_LIVE_MEDIA=1`.

## Connect Claude

Publish a stable copy so Claude doesn't run from the build folder:

```bash
dotnet publish src/PersonalVidIQ.Host -c Release -o ~/.local/share/personalvidiq
```

**Claude Code:**

```bash
claude mcp add --scope user personalvidiq -- /opt/homebrew/bin/dotnet ~/.local/share/personalvidiq/personalvidiq.dll mcp
```

**Claude Desktop:** quit Claude Desktop fully (Cmd+Q) first, because it rewrites its config when it quits and drops edits made while it was running. Then add this to `~/Library/Application Support/Claude/claude_desktop_config.json`, keeping the keys already there (use the full path; `~` is not expanded):

```json
{
  "mcpServers": {
    "personalvidiq": {
      "command": "/opt/homebrew/bin/dotnet",
      "args": ["/Users/<you>/.local/share/personalvidiq/personalvidiq.dll", "mcp"]
    }
  }
}
```

Or run `scripts/connect-claude-desktop.sh` from Terminal.app with Desktop quit; it does this for you.

Then start a new Claude session and ask it to "run get_status on personalvidiq".

### Tools

| Tool | What it does | Quota |
|---|---|---|
| `get_status` | Setup check, storage and today's quota | 0 |
| `search_youtube` | Search videos on a topic, with stats | 101 (cached 24 h, 50/day cap) |
| `get_channel` | Channel details and stats | 1 |
| `get_channel_videos` | Recent or most-viewed uploads, optional Shorts/long-form filter | ~3–9 |
| `get_video` | Video details, stats and rates | 1 |
| `analyze_video` | Velocity, history, rates and outlier score | ~4 |
| `compare_videos` | Up to 10 videos side by side | 1 |
| `compare_channels` | Up to 5 channels over 1–30 days | ~3 each |
| `find_outliers` | A channel's videos beating its own baseline | ~3 |
| `track_channel` / `track_video` | Start building history | ~3 / 1–2 |
| `untrack_channel` / `untrack_video` / `list_tracked` | Manage tracking | 0 |
| `refresh_tracked` | Snapshot what's due, pick up new uploads (`force`, `dryRun`) | ~1–10 |
| `research_keyword` | What ranks for a keyword and how crowded it is (no search volume) | ~102 (2 if cached) |
| `get_keyword_ideas` | Best-performing keywords and topics across tracked channels | 0 |
| `discover_trends` | Keywords emerging across tracked channels | 0 |
| `get_recent_uploads` | What tracked channels uploaded recently and how it's doing | 0 |
| `get_video_idea_evidence` | Outliers, keywords and gaps to base video ideas on | 0 (~2) |
| `get_video_comments` | Comments for 1–10 videos, with questions flagged and top comments | 1 per 100 comments per video, plus 1 for the video lookup |
| `get_video_change_history` | Title, description, tag and thumbnail changes, with views/day before and after | 0 |
| `estimate_earnings` | Earnings range from views and an RPM range (an estimate, not YouTube data) | 0-1 (about 3 for a channel with little stored data) |
| `find_similar_channels` | Related channels, each with the evidence for why | about 5 (+100 per keyword searched) |
| `get_video_transcript` | A video's captions as text, in parts when long (yt-dlp) | 0 |
| `watch_video` | 4–20 still frames from a video or a time range (yt-dlp, ffmpeg) | 0 |

User secrets are read from `~/.microsoft/usersecrets/`, so the published copy picks up the same API key.
stdout is reserved for the MCP protocol; logs go to stderr (Claude Desktop shows them in its MCP logs).

## Building history

Velocity and growth need repeated snapshots. Nothing runs in the background: ask Claude to run `refresh_tracked`
at the start of a session, or run it yourself:

```bash
dotnet run --project src/PersonalVidIQ.Host -- collect            # what's due
dotnet run --project src/PersonalVidIQ.Host -- collect --dry-run  # preview and estimated cost
```

New videos are snapshotted every 3 h for their first 48 h, then daily, then weekly after 30 days.

## Data retention

YouTube's API policies allow storing public statistics for at most 30 days. PersonalVidIQ deletes snapshots
older than `DataCollection:SnapshotRetentionDays` (max 30), and untracked videos/channels not refreshed in 30 days.
This runs whenever the MCP server starts, or on demand:

```bash
dotnet run --project src/PersonalVidIQ.Host -- purge
```

## Configuration

Defaults live in `src/PersonalVidIQ.Host/appsettings.json`. Override with user secrets or environment
variables (`YouTube__DailySearchCallCap=20`). See `.env.example` for names. `SnapshotRetentionDays`
cannot exceed 30 (YouTube API Developer Policies III.E.4).
