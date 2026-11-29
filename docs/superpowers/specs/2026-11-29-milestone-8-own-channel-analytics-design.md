# Milestone 8: your own channels' analytics (OAuth)

Design, 2026-11-29. Agreed with the user in conversation. Points marked **(my call)** were filled in by Claude and are open to correction.

## Intent

The user runs several YouTube channels and wants to learn what makes a great video from their **own** numbers, through Claude, for $0. The public API can't see private analytics. This milestone adds a local Google sign-in per channel and tools that read the YouTube Analytics API.

The user's priorities, in their words: "most stuff about packaging, title and thumbnail, and then AVD, stuff that make a great video, and views". Thumbnail CTR isn't in the API; the user is fine bringing Studio data themselves ("if need be i can always download or screenshot studio data").

Success: from a Claude chat, the user can ask how a video's packaging and opening performed, compare their videos on the measures that matter, and see the effect of a title or thumbnail change, for the default channel without naming it.

## Goals

- `personalvidiq auth` CLI: connect a channel through Google sign-in in the browser, renew sign-ins, list, remove, and set the default.
- Five MCP tools:

| Tool | What it answers | Sources |
|---|---|---|
| `get_my_videos` | My uploads (including unlisted and private) with headline numbers | Data API (OAuth) + Analytics |
| `analyze_my_video` | One video in depth: views over time, AVD and % viewed, retention curve with hook and drop-offs, traffic sources and search terms, subscribers vs not, title and thumbnail changes with real before/after numbers, imported CTR if any | Analytics + stored change history + Studio import |
| `compare_my_videos` | Up to 10 of my videos side by side on packaging and retention measures | Analytics + Studio import |
| `get_my_channel_analytics` | Channel overview for a period: daily views, watch time, AVD, subscribers, top videos | Analytics |
| `import_studio_export` | Load a YouTube Studio CSV export so impressions and CTR join the other numbers | A file the user downloads |

- `get_status` shows each connected channel, the default, and when each sign-in runs out.

## Non-goals

- Revenue. The `yt-analytics-monetary.readonly` scope is not requested.
- Changing videos (titles, thumbnails). That needs a write scope; it's a later milestone if wanted.
- Thumbnail impressions and CTR from the API. They aren't offered; the Studio import covers them.
- Storing analytics. YouTube keeps the history; every report is fetched live.
- Publishing the Google app or getting it verified. It stays in Testing (user's decision), so sign-ins last 7 days.

## Anti-goals

- A sign-in token ever written in plain text: to disk, the repo, logs, tool output or stdout.
- Any of the 26 existing tools depending on a sign-in. Without one, they keep working unchanged.
- A hosted endpoint or anything listening beyond the few minutes of a sign-in, and then only on 127.0.0.1.
- Real channel data committed to the public repo, including the default channel's handle in tracked config.
- Silent failure when a sign-in has run out: the error must say exactly which command fixes it.

## Constraints

- Google Cloud setup is done by the user: project on one of the user's Google accounts; Analytics API on; consent screen External, **Testing**; scopes `youtube.readonly` and `yt-analytics.readonly`; the channel-owning account is a test user; Desktop OAuth client. Client ID and secret are in .NET user secrets as `YouTubeOAuth:ClientId` and `YouTubeOAuth:ClientSecret` (Program.cs already loads user secrets, including for the published copy).
- Channels: the user's channels are Brand Accounts under a second Google account (a test user on the consent screen). **The user's main channel is the default** (user's decision). Google ties each sign-in to one channel, so it's one sign-in per channel.
- In Testing, Google cancels a refresh token 7 days after sign-in.
- All existing CLAUDE.md rules hold (stdout, quota labels, layers, thin tools, tests, $0, no paid dependencies). CLAUDE.md's "no OAuth" wording and DECISIONS #1 change to: local OAuth sign-in for the user's own channels, with nothing exposed online.
- Data API calls made with a sign-in count against the same project's 10,000 daily units and go through the existing quota ledger.

## Approaches considered

1. **macOS Keychain + hand-written sign-in + live queries. Chosen by the user.** Refresh tokens live in the Keychain, through `/usr/bin/security` run by the existing process runner. The loopback + PKCE sign-in and token refresh are about 150 lines in the style of the existing YouTube client, tested with the fake-HTTP setup. No new packages. Analytics are fetched live and never stored.
2. **Google's `Google.Apis.Auth` package + a token file.** Fastest to build, but it stores tokens as plain JSON by default, and Keychain support would need custom code anyway. It's also a different style from the rest of the client code. Rejected.
3. **Approach 1 plus daily analytics stored in Postgres.** Offline history and fast comparisons, but the most work, new retention rules, and it copies what YouTube already keeps. Rejected.

## Design

### Sign-in (`personalvidiq auth`)

- **Flow:** Google's recommended installed-app flow. It starts an `HttpListener` on `http://127.0.0.1:<random free port>/`, opens the browser with `/usr/bin/open` to Google's auth URL, and uses PKCE (S256), a random `state`, `access_type=offline` and `prompt=consent` so Google always returns a refresh token. Scopes are `https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/yt-analytics.readonly`. It waits up to 5 minutes, shows a short "You can close this tab" page, exchanges the code at `https://oauth2.googleapis.com/token`, then stops listening.
- **Which channel:** after the exchange, it calls `channels.list?part=snippet&mine=true` with the new token to learn which channel the user picked in Google's chooser. The token is stored under that channel's ID.
- **Commands:**
  - `personalvidiq auth`: connect a channel, or re-connect one that's already known.
  - `personalvidiq auth --renew`: re-run sign-in for every connected channel whose sign-in has run out or will within 24 h, one browser tab at a time. It prints which channel to pick in each tab.
  - `personalvidiq auth --list`: channels, the default, and expiry.
  - `personalvidiq auth --remove @handle`: delete the Keychain item and the record, and revoke the token at `https://oauth2.googleapis.com/revoke` (best effort).
  - `personalvidiq auth --default @handle`: set the default channel.
  
  The first connected channel becomes the default automatically.
- **Storage:**
  - **Keychain:** a generic password, service `PersonalVidIQ.YouTubeOAuth`, account = channel ID, value = refresh token. Written with `security add-generic-password -U`, read with `security find-generic-password -w`, deleted with `security delete-generic-password`. The token is passed as an argument, so it's briefly visible to local `ps`. That's accepted for a personal Mac **(my call)**. It is never logged or echoed.
  - **New table `connected_channels`** (no tokens, no stats): channel ID, handle, title, is-default, connected-at, last-signed-in-at. Rows are kept until removed; they're not YouTube statistics.
- **Access tokens** are cached in memory per process until about a minute before they expire, then refreshed with the refresh token.
- **Expiry:** Google doesn't report it, so a sign-in counts as running out at last-signed-in + `YouTubeOAuth:RefreshTokenLifetimeDays` (default 7; 0 = never, for if the app is ever published). `get_status` lists problems for expired sign-ins and warns within 24 h. A refresh that Google rejects with `invalid_grant` is treated as expired, whatever the clock says.
- **Errors:** a new `YouTubeErrorKind.AuthRequired`, with the ToolGuard label "Sign-in needed". Messages name the exact command, e.g. "Sign-in for <channel> has run out. Run `personalvidiq auth --renew` in Terminal, then try again."
- **Default channel** is stored in `connected_channels`, not in config, so no real handle is in tracked files.

### Shared: the Analytics client (Infrastructure)

- `IYouTubeAnalyticsClient.QueryAsync(channelId, AnalyticsQuery, ct)` calls `GET https://youtubeanalytics.googleapis.com/v2/reports` with `ids=channel==MINE`, `startDate`, `endDate`, `metrics`, `dimensions`, `filters`, `sort` and `maxResults`, using that channel's access token. It returns column headers and rows.
- Errors are mapped like the Data client: 401/`invalid_grant` → AuthRequired; 403 → a readable message; 400 "query not supported" → InvalidInput with the query described.
- Analytics calls are counted in the quota ledger under `youtubeAnalytics.reports` = 1 (informational; that API has its own quota) **(my call)**.
- Dates follow YouTube's Pacific day, matching the existing quota day.
- Data API calls with a sign-in (`channels.list mine=true`, the uploads `playlistItems`, `videos.list`) go through a variant of the existing client that sends a bearer token instead of the API key. Same quota costs and ledger. Private and unlisted videos are visible this way.

### Tools

Every tool takes an optional `channel` (`@handle` or `UC…` of a connected channel) and uses the default otherwise. Every number carries `MetricSource.YouTubeApi`, with "YouTube Analytics (your channel)" as the label, unless it's calculated. Calculated numbers use `CalculatedMetric`, as today.

**`get_my_videos(channel?, maxResults = 25 (1–50), includePrivate = true)`**
- Lists the latest uploads from the uploads playlist (OAuth, so private and unlisted are included, each with its privacy status).
- One Analytics query with `dimensions=video`, `filters=video==id1,id2,…`, over each video's lifetime (from the earliest publish date to yesterday). Metrics: `views,estimatedMinutesWatched,averageViewDuration,averageViewPercentage,subscribersGained,likes,comments,shares`.
- Adds the imported CTR and impressions when a Studio import covers the video.
- About 3 Data units + 1 Analytics query.

**`analyze_my_video(video, channel?)`**

The video must belong to the channel; otherwise it returns InvalidInput naming the right channel if it's connected. The report has these sections:

1. **Views over time:** daily views since publish (`dimensions=day`, `filters=video==id`), plus totals at 48 h, 7 days and 28 days where available, and lifetime.
2. **Watch:** AVD (seconds and `mm:ss`), average % viewed, watch time, video length.
3. **Retention:** 100 points (`dimensions=elapsedVideoTimeRatio`, `metrics=audienceWatchRatio,relativeRetentionPerformance`).
   - **Hook:** watch ratio at the point nearest 30 s, and at 10% of the length for videos under 5 minutes **(my call)**.
   - **Biggest drops:** the 3 largest falls between neighbouring points, leaving out the last 5% (end screens), each with its timestamp.
   - **Relative retention:** the mean of `relativeRetentionPerformance` for the first 10% and overall, labelled as YouTube's comparison with videos of similar length.
   - The raw 100 points are returned compacted to 20 for readability **(my call)**.
4. **Traffic sources:** views and AVD by `insightTrafficSourceType`. The output groups the share as **packaging-driven** (Browse features, Suggested, Shorts feed if present), **search** (YouTube search) and **other**, with a note that this is a proxy for packaging, not CTR.
   - **Top search terms:** `insightTrafficSourceDetail` for `YT_SEARCH`, top 25 sorted by views.
5. **Audience:** views and AVD by `subscribedStatus`.
6. **Packaging changes:** from the Milestone 7 change history. (See "Change history for own videos" below for how versions get recorded.) For each title or thumbnail change, daily views and AVD for up to 7 days before and after, from **Analytics** rather than public snapshots, so it's available whenever the change was recorded. If PersonalVidIQ never stored the video, the section says history needs the video tracked.
7. **CTR:** impressions and CTR from the latest Studio import covering the video, with the export's date range. Otherwise "not available from the API; import a Studio export".

Cost: 1 Data unit + about 6 Analytics queries.

**`compare_my_videos(videos? (1–10 ids/URLs), latest? (1–10), channel?)`**
- Exactly one of `videos` or `latest`.
- Per video: first-7-day views, lifetime views, AVD, average % viewed, hook retention, packaging-driven share, search share, subscribers gained, and imported CTR with its date range. Uses the most recent import per video; videos are ranked by CTR only among those whose imports cover the same range, and the report says which were left out of that ranking.
- Videos younger than 7 days are marked partial.
- The first-7-day window is per video (publish day to publish + 6), one query each. Retention is one query per video, because the API takes a single video for retention.
- The output also ranks the videos on each measure and names the best and worst.
- About 1–3 Data units + 2–3 Analytics queries per video.

**`get_my_channel_analytics(channel?, periodDays = 28 (1–365))`**
- Daily views, watch time, AVD and subscribers gained and lost for the period.
- Totals compared with the previous period of the same length.
- Top 10 videos by views in the period (`dimensions=video`, `sort=-views`, `maxResults=10`).
- Traffic source split for the channel.
- About 4 Analytics queries.

**`import_studio_export(path, channel?, video?)`**

**The real export format** (checked against two real exports the user made on 2026-11-29; only their structure was read):
- **ZIP name:** `Content <start>_<end> <name>.zip`. **The date range is in the file name.** `<name>` is the video title for a single-video export, and the **channel name** for a channel-wide export.
- **Single-video export:** `Table data.csv` + `Totals.csv`.
  - `Table data.csv` header: `Content,Views,Watch time (hours),Subscribers,Thumbnail impressions,Thumbnail click-through rate (%)`.
  - It has only a `Total` row, with no video ID.
- **Channel-wide export:** `Table data.csv` + `Chart data.csv` + `Totals.csv`.
  - `Table data.csv` header: `Content,Video title,Video publish time,Duration,Views,Watch time (hours),Subscribers,Thumbnail impressions,Thumbnail click-through rate (%)`.
  - It has a `Total` row first, then one row per video, with the 11-character video ID in `Content`.
  - **Titles can contain commas and are quoted**, so a proper CSV parser (RFC 4180 quoting) is required; splitting on commas breaks.
- **`Totals.csv`** (`Date,Views`) and **`Chart data.csv`** (`Date,Content,Video title,Video publish time,Duration,Views`, daily per video) are ignored, because the Analytics API already gives daily views.

**How the tool reads it:**
- `path` may be the ZIP, the unzipped folder, or `Table data.csv`. The tool reads `Table data.csv` from the ZIP or folder.
- **Date range:** parsed from the ZIP or folder name with the pattern `YYYY-MM-DD_YYYY-MM-DD`. If missing (e.g. a bare CSV), the optional `startDate` and `endDate` are used. Otherwise the import is refused, with a message asking for them. Every import has a range, so the range is part of the storage key.
- **Columns** are matched by header name, case-insensitive: `Content` (video ID or `Total`), `Views`, `Watch time (hours)`, `Subscribers`, `Thumbnail impressions`, `Thumbnail click-through rate (%)`. The older names `Impressions` and `Impressions click-through rate (%)` are accepted too. Unknown columns are ignored. If there's no impressions or CTR column, the tool returns InvalidInput listing the headers it saw.
- **Rows with a video ID** are imported per video. The `Total` row is skipped in a multi-video table.
- **Which kind:** a table with any video-ID rows is a channel-wide export, and the name in the file name is ignored. A table with only a `Total` row is a single-video export.
- **A single-video export** needs the video. The tool uses `video` if given. Otherwise it matches the title from the file name exactly (case-insensitive, trimmed) against the channel's uploads, fetched with the sign-in. If there's no match or more than one, it returns InvalidInput asking for `video`.
- Only files under the user's home folder are read, ZIPs and CSVs under 10 MB. ZIPs are read in memory (only `Table data.csv`, with a size cap) and never extracted to disk.
- Stored in a new table `studio_imports` (channel, video ID, impressions, CTR, views, AVD, range, imported-at, source file name). A new import for the same channel, video and range replaces the old one. These rows are the user's own file, not API data, so the 30-day API rule doesn't apply; they're kept until replaced or removed with `import_studio_export(path: "", clear: true)` **(my call)**.
- Only reads files under the user's home folder, and only `.csv` files under 10 MB.
- Totals rows (e.g. "Total") are skipped.

### Change history for own videos (my call)

Packaging is the user's top priority, so own videos must collect change history without the user tracking them by hand:

- Whenever an own-channel tool fetches video metadata with a sign-in (`get_my_videos`, `analyze_my_video`, `compare_my_videos`), the metadata is saved through `VideoStore.UpsertAsync`. Versions are recorded, including for private and unlisted videos.
- `refresh_tracked` also checks the latest 50 uploads of each connected channel whose sign-in is valid (about 2 Data units per channel) and records versions. Thumbnail hash checks run for those videos exactly as for tracked ones. An expired sign-in skips this with a note and never fails the refresh.
- The collector never untracks a video because the public API doesn't return it, when that video belongs to a connected channel (it may be private).
- The 30-day rules stay as they are for every stored row, including own videos. A comparison only needs the days around a change.

### Quota for Analytics (my call)

The Analytics API has its own quota, separate from the Data API's 10,000 units. Analytics calls are counted in the ledger as a **separate counter** (`AnalyticsQueries` on the quota day). It's shown in `get_status` and **never** counts toward `DailyQuotaUnits` or the local guard. Data API calls made with a sign-in count exactly as today.

### Shorts and short videos (my call)

For videos of `ShortsMaxDurationSeconds` or less:
- The hook is the watch ratio at 25% of the length.
- Ratios above 1.0 (looping) are kept, and the report notes that Shorts loop, so values over 100% mean rewatches.
- "Biggest drops" ignores rises.

For long-form videos under 5 minutes, the hook is at 10% of the length. Otherwise it's at the point nearest 30 s.

### Default channel (my call)

The first channel connected becomes the default. `personalvidiq auth --default @handle` changes it. The setup notes tell the user to connect their main channel first.

### Status and docs

- `get_status` gains `OwnChannels`: per connected channel the handle, title, default flag, signed-in-at, runs-out-at and state (ok, expiring, expired). It also adds problems for expired sign-ins and a missing client ID or secret.
- `CLAUDE.md`: rewrite the first paragraph's "no … OAuth" and decision #1 references to say a local sign-in for the user's own channels. Add the five tools, Milestone 8 in Status, the `auth` commands in Commands, and the Keychain in Environment.
- `DECISIONS.md`: decision #13 (local OAuth for own channels, Testing mode, Keychain, live queries, no revenue, the main channel as default, stored locally) and Milestone 8 notes.
- `README.md`: a sign-in section (setup summary and the `auth` commands, without real handles), plus the tools table.
- `PRIVACY.md`: mention that sign-ins are kept in the macOS Keychain, that Studio imports are stored locally, and the `--remove` command.

### Testing

- **Unit, no network or processes:**
  - PKCE and auth-URL building;
  - the token exchange and refresh with FakeHttpHandler fixtures, including `invalid_grant` → AuthRequired;
  - the Keychain store against a fake IProcessRunner (exact `security` args; token never in logs);
  - expiry state maths;
  - Analytics query building and response parsing with saved fixtures;
  - hook and drop-off calculation;
  - traffic grouping;
  - first-7-day windows;
  - **No tests or fixtures for Studio export files** (the user's decision, 2026-11-29: "they can always change"). There are no ZIP or CSV fixtures. The importer instead fails loudly with the headers it saw, so a format change shows up on first use and gets fixed then. Code that doesn't depend on the export layout is still tested: storing an import, keeping the latest per video, and same-range CTR ranking in `compare_my_videos`;
  - every service with fakes.
- **Loopback listener:** a test that starts it, sends a fake redirect with the right and the wrong `state`, and checks the result. It runs on 127.0.0.1 only.
- **Integration:** migrations for `connected_channels` and `studio_imports`; the stdio server lists 31 tools; a tool called without a sign-in returns "Sign-in needed".
- **Live, gated:** `PERSONALVIDIQ_LIVE_OAUTH=1` runs one `get_my_channel_analytics` for the default channel (needs a real sign-in; skipped otherwise).

## Left to the builder

- DTO shapes and names, file placement and the split into plan tasks.
- How the bearer-token variant of the Data client shares code with the API-key client.
- Exact Analytics metric lists per query, within what Google allows (an invalid combination is a test failure, not a design change).
- Browser-opening fallback: if `/usr/bin/open` fails, print the URL for the user to open.
