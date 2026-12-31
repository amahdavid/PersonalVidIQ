# PersonalVidIQ

An MCP server for researching YouTube channels and videos from an AI assistant such as Claude or
ChatGPT. It finds videos that beat a channel's usual numbers, compares channels, and reads analytics
for channels you own.

I run two YouTube channels and wanted research data I could trust without paying for a subscription.
It runs entirely on my Mac and costs $0 a month.

**Stack:** C#, .NET 10, PostgreSQL, EF Core, MCP C# SDK, xUnit

## How it's designed

- **Layered:** the 31 MCP tools are thin wrappers. The logic sits in services that can be tested
  without YouTube or a database.
- **Honest numbers:** calculated metrics are labelled as not coming from YouTube. If there isn't
  enough data, the tool says so.
- **Quota-aware:** YouTube limits API use per day. Calls are counted in PostgreSQL, searches are
  cached for 24 hours, and calls that would go over the limit are refused.
- **Private sign-in:** Google sign-in uses OAuth with PKCE. Tokens are kept in the macOS Keychain,
  and own-channel analytics are never stored.
- **Tested:** 490+ unit and integration tests, including runs against a real PostgreSQL database.

It works over local stdio, so any MCP client that can start a local server can use it. I use it with
Claude. Design decisions are in [DECISIONS.md](DECISIONS.md).

Not affiliated with vidIQ or YouTube.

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

## Connect an MCP client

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

**ChatGPT desktop app** (not tested yet): open Settings → MCP servers → Add server, choose STDIO, and enter the same
command and arguments. Codex shares that setup.

Then start a new session and ask it to "run get_status on personalvidiq".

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
| `get_my_videos` | Your uploads (incl. unlisted and private) with lifetime views, AVD, % viewed, subscribers | about 3 + 1 Analytics query |
| `analyze_my_video` | One of your videos: views over time, retention hook and drop-offs, packaging vs search traffic, search terms, before/after title and thumbnail changes, imported CTR | about 1 + 5 Analytics queries |
| `compare_my_videos` | Up to 10 of your videos ranked on first-week views, AVD, % viewed, hook, packaging share, CTR | 1–3 + 3 Analytics queries per video |
| `get_my_channel_analytics` | Your channel over a period vs the previous one: daily views, watch time, AVD, subscribers, top videos, traffic | 0–1 + about 4 Analytics queries |
| `import_studio_export` | Load a YouTube Studio export so thumbnail impressions and CTR join the numbers | 0–1 |

User secrets are read from `~/.microsoft/usersecrets/`, so the published copy picks up the same API key.
stdout is reserved for the MCP protocol; logs go to stderr (Claude Desktop shows them in its MCP logs).

## Your own channels (Google sign-in)

The `*_my_*` tools and `import_studio_export` read your own channels' YouTube Analytics. They need a one-time setup in Google Cloud and a sign-in per channel; everything else works without it.

1. In the Google Cloud project that holds your API key: enable the **YouTube Analytics API**; set up the OAuth consent screen (External, **Testing**, scopes `youtube.readonly` and `yt-analytics.readonly`, and add the Google account that owns your channels as a test user); create an OAuth client of type **Desktop app**.
2. Save the client in user secrets (never in the repo):

   ```bash
   dotnet user-secrets set "YouTubeOAuth:ClientId" "<client id>" --project src/PersonalVidIQ.Host
   dotnet user-secrets set "YouTubeOAuth:ClientSecret" "<client secret>" --project src/PersonalVidIQ.Host
   ```

3. Connect a channel: run `dotnet run --project src/PersonalVidIQ.Host -- auth` (or `personalvidiq auth` with the published copy). Your browser opens; pick the channel. Connect your main channel first: the first one becomes the default (change it with `auth --default @handle`).
4. In Testing mode Google cancels each sign-in after 7 days. Run `auth --renew` about once a week; `get_status` warns a day ahead. `auth --list` shows connected channels and `auth --remove @handle` disconnects one.

Sign-ins are stored in the macOS Keychain (`PersonalVidIQ.YouTubeOAuth`). Analytics are fetched live and never stored. Thumbnail impressions and CTR aren't in the API: export them from YouTube Studio (Analytics → Advanced mode → download → CSV) and load the ZIP with `import_studio_export`.

## Using it on two Macs

Install PersonalVidIQ on each Mac (the one-time setup above, including your own user secrets). Each Mac keeps its own database and history; only the list of what's tracked is shared, through iCloud Drive:

```bash
dotnet ~/.local/share/personalvidiq/personalvidiq.dll export-tracked   # on the Mac with the list
dotnet ~/.local/share/personalvidiq/personalvidiq.dll import-tracked   # on the other Mac, once iCloud has synced
```

The file is `iCloud Drive/PersonalVidIQ/tracked.json` and holds only channel and video IDs. Import only adds; untrack on each Mac separately. Sign in to your own channels (`auth`) on each Mac too.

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
