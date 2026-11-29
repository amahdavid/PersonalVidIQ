# Milestone 8 Own-Channel Analytics Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a local Google sign-in per channel, plus five MCP tools that read the user's own YouTube Analytics: `get_my_videos`, `analyze_my_video`, `compare_my_videos`, `get_my_channel_analytics` and `import_studio_export`.

**Architecture:**
- OAuth core lives in Infrastructure: token HTTP client, Keychain store through `/usr/bin/security`, and a loopback listener. It sits behind Application interfaces.
- The `auth` CLI command lives in Host.
- The Analytics client and a bearer-token Data client sit next to the existing `YouTubeDataClient`.
- Analytics are fetched live and never stored. Pure calculation functions live in `Application/Analytics`, and the tool classes stay thin.

**Tech Stack:** .NET 10, ModelContextProtocol 2.4.0, EF Core 10 + Npgsql, xUnit v3, macOS `security` and `open`. No new NuGet packages.

**Spec:** `docs/superpowers/specs/2026-11-29-milestone-8-own-channel-analytics-design.md`. Read it first.

## Global Constraints

- **Secrets:** client ID and secret come from config `YouTubeOAuth:ClientId` and `YouTubeOAuth:ClientSecret` (user secrets). Refresh tokens are stored only in the macOS Keychain: service `PersonalVidIQ.YouTubeOAuth`, account = channel ID. No token or secret is ever logged, put in an exception message, returned in tool output, or written to stdout on the `mcp` path.
- **Scopes:** exactly `https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/yt-analytics.readonly`. Requests use `access_type=offline`, `prompt=consent`, PKCE S256 and a random `state`. The loopback binds to `127.0.0.1` only. Sign-in times out after 5 minutes.
- **Endpoints:**
  - auth: `https://accounts.google.com/o/oauth2/v2/auth`
  - token: `https://oauth2.googleapis.com/token`
  - revoke: `https://oauth2.googleapis.com/revoke`
  - analytics: `https://youtubeanalytics.googleapis.com/v2/reports` with `ids=channel==MINE`
- **Options `YouTubeOAuth`:** `ClientId`, `ClientSecret`, `RefreshTokenLifetimeDays` (default 7, range 0–365; 0 means never expires), `SignInTimeoutSeconds` (300).
- **Quota:**
  - Data API calls made with a sign-in use the existing ledger and costs.
  - Analytics calls are recorded as endpoint `youtubeAnalytics.reports` with **0 units**, so they appear in `CallsByEndpoint` but never count toward `DailyQuotaUnits`.
  - Tool descriptions state both the Data units and the Analytics queries.
- **Errors:** new `YouTubeErrorKind.AuthRequired`, with ToolGuard label "Sign-in needed". Messages name the exact fix command (`personalvidiq auth --renew`, or `personalvidiq auth` when nothing is connected).
- **Channel option:** every new tool takes an optional `channel` (`@handle` or `UC…`) that must be a connected channel. When omitted, the default connected channel is used.
- **Metric labels:** own-channel numbers are labelled "YouTube Analytics (your channel)". Calculated numbers use `CalculatedMetric`.
- **Shorts** are `ShortsMaxDurationSeconds` or less (default 180).
- **Retention hook:** for Shorts, the watch ratio at 25% of the length; for long-form under 5 minutes, at 10%; otherwise at the point nearest 30 s.
- **Studio exports:** no tests and no fixtures for export files (user decision). The parser must use RFC 4180 CSV quoting.
- **Repo is public:** no real channel handles, IDs or numbers in tracked files.
- Every existing rule in CLAUDE.md holds.

## Review Focus

1. **Refresh token rejected (`invalid_grant`) before the 7 days are up** (e.g. the user revoked access). Expected: AuthRequired naming `personalvidiq auth --renew`, and the channel marked expired in status. Test in Task 1.
2. **A tool called with nothing connected.** Expected: "Sign-in needed … run `personalvidiq auth`", with no crash and no Keychain prompt. Test in Task 3.
3. **A token leaking into output.** Expected: the token never appears in log lines, exception text or tool results, including when the `security` command fails. Test in Task 1 (assert the token string is absent from the exception message and captured logs).
4. **A video from another connected channel passed to `analyze_my_video`.** Expected: InvalidInput naming the right channel. Test in Task 5.
5. **A private own video during `refresh_tracked`.** Expected: it's not untracked. Test in Task 8.

---

### Task 1: OAuth core (options, PKCE, token client, Keychain, connected channels)

**Files:**
- Create:
  - `src/PersonalVidIQ.Application/Options/YouTubeOAuthOptions.cs`
  - `src/PersonalVidIQ.Application/Interfaces/IOAuthTokenClient.cs`
  - `src/PersonalVidIQ.Application/Interfaces/IRefreshTokenStore.cs`
  - `src/PersonalVidIQ.Application/Interfaces/IConnectedChannelStore.cs`
  - `src/PersonalVidIQ.Application/Interfaces/IOwnChannelAuth.cs`
  - `src/PersonalVidIQ.Application/OAuth/Pkce.cs`
  - `src/PersonalVidIQ.Application/OAuth/SignInState.cs`
  - `src/PersonalVidIQ.Application/Services/OwnChannelAuth.cs`
  - `src/PersonalVidIQ.Domain/Entities/ConnectedChannel.cs`
  - `src/PersonalVidIQ.Infrastructure/OAuth/OAuthTokenClient.cs`
  - `src/PersonalVidIQ.Infrastructure/OAuth/KeychainRefreshTokenStore.cs`
  - `src/PersonalVidIQ.Infrastructure/Persistence/ConnectedChannelStore.cs`
  - migration `AddConnectedChannels`
- Modify: `YouTubeApiException.cs` (AuthRequired), `ToolGuard.cs`, `PersonalVidIQDbContext.cs`, both DependencyInjection files, `appsettings.json` (`YouTubeOAuth` section with `RefreshTokenLifetimeDays` and `SignInTimeoutSeconds` only, never the ID or secret)
- Test: `tests/PersonalVidIQ.UnitTests/OAuth/*Tests.cs`, `tests/PersonalVidIQ.IntegrationTests/Persistence/ConnectedChannelStoreTests.cs`

**Interfaces (produced):**
- **PKCE and auth URL:**
  - `static (string Verifier, string Challenge) Pkce.Create()`: verifier of 64 URL-safe chars; challenge is base64url(SHA-256(verifier)) without padding.
  - `static string Pkce.BuildAuthUrl(string clientId, string redirectUri, string challenge, string state)`
- **Token client:**
  - `record TokenResponse(string AccessToken, DateTimeOffset ExpiresAtUtc, string? RefreshToken)`
  - `IOAuthTokenClient`:
    - `ExchangeCodeAsync(string code, string verifier, string redirectUri, ct) -> Task<TokenResponse>`
    - `RefreshAsync(string refreshToken, ct) -> Task<TokenResponse>`
    - `RevokeAsync(string token, ct) -> Task`
  - `invalid_grant` → `YouTubeApiException(AuthRequired, …)`.
- **Keychain store:** `IRefreshTokenStore`:
  - `GetAsync(string channelId, ct) -> Task<string?>`
  - `SaveAsync(string channelId, string refreshToken, ct)`
  - `DeleteAsync(string channelId, ct)`
- **Connected channels:**
  - Entity `ConnectedChannel { string ChannelId (PK); string Handle; string Title; bool IsDefault; DateTimeOffset ConnectedAtUtc; DateTimeOffset LastSignedInAtUtc; }`
  - `IConnectedChannelStore`:
    - `ListAsync`
    - `FindAsync(channelIdOrHandle)` (case-insensitive handle, with or without `@`)
    - `UpsertAsync(ConnectedChannel)`: the first row becomes the default.
    - `SetDefaultAsync(channelId)`: exactly one default.
    - `RemoveAsync(channelId)`: if the default is removed, the oldest remaining becomes the default.
- **Sign-in state:** `enum SignInState { Ok, Expiring, Expired }`; `static SignInState SignInStateCalc.For(DateTimeOffset lastSignedIn, int lifetimeDays, DateTimeOffset now)`. Expiring means within 24 h; lifetime 0 means always Ok.
- **Own-channel auth:**
  - `record OwnChannel(string ChannelId, string Handle, string Title, bool IsDefault, SignInState State, DateTimeOffset? RunsOutAtUtc)`
  - `IOwnChannelAuth`:
    - `ResolveAsync(string? channel, ct) -> Task<OwnChannel>`: throws AuthRequired when nothing is connected or the channel is expired, and InvalidInput when the channel isn't connected (listing the connected handles).
    - `GetAccessTokenAsync(string channelId, ct) -> Task<string>`: cached in memory until 60 s before expiry; refreshed through IOAuthTokenClient; on `invalid_grant`, stamps the channel as expired by setting `LastSignedInAtUtc` to the minimum and rethrows AuthRequired.
    - `ListAsync(ct) -> Task<IReadOnlyList<OwnChannel>>`

- [ ] **Step 1: Write failing tests**
  - `Pkce_challenge_matches_rfc7636_example`: verifier `dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk` → challenge `E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM`.
  - `Auth_url_has_required_params`: contains `access_type=offline`, `prompt=consent`, `code_challenge_method=S256`, both scopes (URL-encoded), `state`, and a `redirect_uri` starting with `http://127.0.0.1:`.
  - `Exchange_posts_form_and_maps_response`: FakeHttpHandler with a token fixture; asserts form fields `grant_type=authorization_code`, `code_verifier`, `client_id`, `client_secret`.
  - `Refresh_invalid_grant_throws_auth_required`, and `Token_never_in_exception_message` (Review Focus 3).
  - `Keychain_save_uses_security_add_generic_password`:
    - the fake IProcessRunner records `/usr/bin/security` with args `add-generic-password -U -s PersonalVidIQ.YouTubeOAuth -a <channelId> -w <token>`;
    - Get uses `find-generic-password -s … -a … -w` and trims the trailing newline;
    - Delete uses `delete-generic-password`;
    - exit 44 ("item not found") on Get → null;
    - a failing `security` call → YouTubeApiException whose message does not contain the token.
  - `SignInState` for 6 days old (Expiring), 8 days (Expired), lifetime 0 (Ok).
  - `GetAccessToken_caches_until_near_expiry`, and `GetAccessToken_invalid_grant_marks_expired` (Review Focus 1).
  - `Resolve_with_nothing_connected_throws_auth_required_naming_personalvidiq_auth`.
  - Integration (ConnectedChannelStore): first upsert is default; SetDefault leaves exactly one; removing the default promotes the oldest; handle lookup is case-insensitive with or without `@`.
- [ ] **Step 2: Run them and see them fail.** `dotnet test --project tests/PersonalVidIQ.UnitTests --filter-class "*Pkce*"` gives build errors.
- [ ] **Step 3: Implement.**
  - Register `IOAuthTokenClient` with `AddHttpClient` (30 s timeout).
  - `KeychainRefreshTokenStore` runs `/usr/bin/security` through the existing `IProcessRunner` with a 15 s timeout.
  - `YouTubeOAuthOptions` is validated on start. `ClientId` and `ClientSecret` are optional, so the server starts without them; using them when missing throws AuthRequired, saying the client isn't configured.
  - Migration: `dotnet ef migrations add AddConnectedChannels --project src/PersonalVidIQ.Infrastructure --output-dir Persistence/Migrations`.
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` all pass.
- [ ] **Step 5: Commit.** `git commit -m "OAuth core: PKCE, token client, Keychain store, connected channels"`

### Task 2: `personalvidiq auth` command

**Files:**
- Create:
  - `src/PersonalVidIQ.Infrastructure/OAuth/LoopbackListener.cs`
  - `src/PersonalVidIQ.Infrastructure/OAuth/BrowserLauncher.cs`
  - `src/PersonalVidIQ.Application/Services/SignInService.cs`
  - `src/PersonalVidIQ.Application/Interfaces/ISignInService.cs`
- Modify: `src/PersonalVidIQ.Host/Program.cs` (new `auth` case)
- Test: `tests/PersonalVidIQ.UnitTests/OAuth/SignInServiceTests.cs`, `tests/PersonalVidIQ.IntegrationTests/OAuth/LoopbackListenerTests.cs`

**Interfaces:**
- **Consumes:** Task 1 types; `IOwnChannelDataClient.GetMineAsync` (defined here, implemented in Task 3; for Task 2, define the interface and a minimal implementation that calls `channels.list?part=snippet&mine=true` with a bearer token).
- **Produces:**
  - `ILoopbackListener.StartAsync(ct) -> Task<(string RedirectUri, Task<LoopbackResult> Result)>`; `record LoopbackResult(string? Code, string? State, string? Error)`. It binds to `http://127.0.0.1:<free port>/`, answers the first request with a small HTML "You can close this tab", and stops.
  - `IBrowserLauncher.Open(string url) -> bool`: runs `/usr/bin/open <url>` and returns false on failure.
  - `ISignInService`:
    - `ConnectAsync(ct) -> Task<OwnChannel>`
    - `RenewDueAsync(ct) -> Task<IReadOnlyList<OwnChannel>>`
    - `RemoveAsync(string channel, ct)`
    - `SetDefaultAsync(string channel, ct)`
  - CLI:
    - `personalvidiq auth` → Connect
    - `auth --renew` → RenewDue (channels Expired or Expiring; before each, prints "Sign in and pick <Title> (@handle)")
    - `auth --list` → table of handle, title, default, state, runs-out time
    - `auth --remove @h`
    - `auth --default @h`
  - Console output is allowed here: this isn't the `mcp` path.

- [ ] **Step 1: Write failing tests**
  - `Connect_rejects_state_mismatch` (listener result with a different state → InvalidInput, no token exchange).
  - `Connect_saves_token_under_channel_from_mine_and_upserts_record`.
  - `Connect_prints_url_when_browser_fails` (the fake launcher returns false; the service exposes the URL through a callback the CLI prints).
  - `Remove_revokes_best_effort_and_deletes_keychain_and_record` (revoke failure ignored).
  - `RenewDue_only_signs_in_expired_or_expiring`.
  - Integration: the `LoopbackListener` returns code and state from a real HTTP GET to the redirect URI, and binds to 127.0.0.1.
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** Connect flow:
  1. PKCE and state.
  2. Start the listener.
  3. Open the browser, or print the URL.
  4. Await the result with `SignInTimeoutSeconds`.
  5. Exchange the code.
  6. `GetMineAsync`.
  7. Save to the Keychain.
  8. Upsert the record with `LastSignedInAtUtc = now`.
  9. Print "Connected <Title> (@handle)", plus "(default)" when applicable.
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` pass.
- [ ] **Step 5: Commit.** `git commit -m "Add personalvidiq auth command"`

### Task 3: Analytics client, bearer Data client, status

**Files:**
- Create:
  - `src/PersonalVidIQ.Application/Interfaces/IYouTubeAnalyticsClient.cs`
  - `src/PersonalVidIQ.Application/Interfaces/IOwnChannelDataClient.cs`
  - `src/PersonalVidIQ.Application/DTOs/Analytics/AnalyticsModels.cs`
  - `src/PersonalVidIQ.Infrastructure/YouTube/YouTubeAnalyticsClient.cs`
  - `src/PersonalVidIQ.Infrastructure/YouTube/OwnChannelDataClient.cs`
- Modify: `YouTubeOptions.cs` (QuotaCosts `youtubeAnalytics.reports` = 0), `SystemStatus.cs`, `SystemStatusService.cs`, DI
- Test: `tests/PersonalVidIQ.UnitTests/YouTube/YouTubeAnalyticsClientTests.cs`, `OwnChannelDataClientTests.cs`, `Status/SystemStatusServiceTests.cs`; fixtures `analytics-video-lifetime.json`, `analytics-retention.json`, `analytics-traffic.json`

**Interfaces (produced):**
- **Analytics client:**
  - `record AnalyticsQuery(DateOnly Start, DateOnly End, IReadOnlyList<string> Metrics, IReadOnlyList<string>? Dimensions = null, string? Filters = null, string? Sort = null, int? MaxResults = null)`
  - `record AnalyticsTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<JsonElement>> Rows)`, with helpers `double? Number(int row, string column)` and `string? Text(int row, string column)`.
  - `IYouTubeAnalyticsClient.QueryAsync(string channelId, AnalyticsQuery q, ct) -> Task<AnalyticsTable>`. It gets the token from `IOwnChannelAuth`, sends `ids=channel==MINE`, and records `youtubeAnalytics.reports` with 0 units.
  - Error mapping:
    - 401 → refresh once and retry, then AuthRequired;
    - 400 → InvalidInput "YouTube Analytics doesn't support this query: <message>";
    - 403 → Other with Google's message;
    - 5xx → retries as in the Data client.
- **Bearer Data client:** `IOwnChannelDataClient`:
  - `GetMineAsync(string accessToken, ct) -> Task<ChannelData>`
  - `GetUploadsAsync(string channelId, int max, ct) -> Task<IReadOnlyList<PlaylistVideo>>`
  - `GetVideosAsync(string channelId, IReadOnlyCollection<string> ids, ct) -> Task<VideoBatch>`, which includes `privacyStatus` from part `status`; add `string? PrivacyStatus` to VideoData or to a wrapper record (builder's choice).
  
  It shares mapping and quota recording with `YouTubeDataClient`: extract the shared parts rather than copying them.
- **Status:** `SystemStatus` gains `IReadOnlyList<OwnChannel>? OwnChannels` and `int AnalyticsQueriesToday`. Problems:
  - "Google sign-in client not configured (YouTubeOAuth:ClientId/ClientSecret)", when channels are connected but the client is missing;
  - "<Title>: sign-in ran out — run personalvidiq auth --renew";
  - "<Title>: sign-in runs out <time>" (warning text) when Expiring.

- [ ] **Step 1: Write failing tests**
  - Query string building: `ids=channel==MINE`, dates `yyyy-MM-dd`, comma-joined metrics and dimensions.
  - Table parsing from the fixtures.
  - `Analytics_call_records_zero_units` (the ledger fake gets `youtubeAnalytics.reports`, 0).
  - `Unauthorized_refreshes_once_then_auth_required`.
  - `Bad_query_maps_to_invalid_input`.
  - Bearer client sends `Authorization: Bearer` and no `key=` parameter.
  - Status lists own channels and problems.
  - Review Focus 2: an own-channel tool path with nothing connected → AuthRequired message containing `personalvidiq auth`.
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` pass.
- [ ] **Step 5: Commit.** `git commit -m "Add YouTube Analytics client, bearer Data client and own-channel status"`

### Task 4: `get_my_videos` and `get_my_channel_analytics`

**Files:**
- Create:
  - `src/PersonalVidIQ.Application/Services/MyChannelService.cs`
  - `src/PersonalVidIQ.Application/Interfaces/IMyChannelService.cs`
  - `src/PersonalVidIQ.Application/DTOs/Analytics/MyVideosReport.cs`
  - `MyChannelReport.cs`
  - `src/PersonalVidIQ.Mcp/Tools/MyChannelTools.cs`
- Test: `tests/PersonalVidIQ.UnitTests/Services/MyChannelServiceTests.cs`; `StdioServerTests` expected list

**Interfaces:**
- **Consumes:** Task 1 `IOwnChannelAuth.ResolveAsync`; Task 3 clients; `IVideoStore.UpsertAsync` (records metadata versions, per the spec's "Change history for own videos").
- **Produces:**
  - `IMyChannelService.GetMyVideosAsync(string? channel, int maxResults, bool includePrivate, ct) -> Task<MyVideosReport>`
  - `IMyChannelService.GetChannelAnalyticsAsync(string? channel, int periodDays, ct) -> Task<MyChannelReport>`
  - **Reused by Tasks 5–7:**
    - `MyVideoRow(VideoId, Title, PrivacyStatus, PublishedAtUtc, DurationSeconds, Format, Views, WatchMinutes, AvdSeconds, AvgPercentViewed, SubscribersGained, Likes, Comments, Shares, StudioCtr?)`
    - `record StudioCtr(double? Impressions, double? CtrPercent, DateOnly Start, DateOnly End)`

- [ ] **Step 1: Write failing tests**
  - `maxResults` clamps to 1–50 with a note.
  - `includePrivate=false` drops private and unlisted.
  - One Analytics query with `dimensions=video` and `filters=video==a,b,c`, from the earliest publish date to yesterday (Pacific).
  - Metadata upserted through the video store with no tracking source.
  - The channel report:
    - daily rows for the period;
    - totals and previous-period totals with change %;
    - the top 10 query uses `sort=-views` and `maxResults=10`;
    - a traffic split by `insightTrafficSourceType`;
    - `periodDays` clamps to 1–365.
  - StudioCtr is null until Task 7 (leave an `IStudioImportStore` lookup returning empty: define the interface here, implemented in Task 7).
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.**
  - `get_my_videos(channel?, maxResults = 25, includePrivate = true)`: "Your uploads (including unlisted and private) with lifetime views, watch time, AVD, % viewed and subscribers gained. About 3 quota units + 1 Analytics query."
  - `get_my_channel_analytics(channel?, periodDays = 28)`: "Your channel over a period: daily views, watch time, AVD and subscribers, the change from the previous period, top 10 videos and traffic sources. 0 quota units + about 4 Analytics queries."
  - Add both to StdioServerTests.
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` pass.
- [ ] **Step 5: Commit.** `git commit -m "Add get_my_videos and get_my_channel_analytics"`

### Task 5: `analyze_my_video`

**Files:**
- Create:
  - `src/PersonalVidIQ.Application/Analytics/RetentionAnalyzer.cs`
  - `TrafficGrouper.cs`
  - `src/PersonalVidIQ.Application/DTOs/Analytics/MyVideoAnalysis.cs`
- Modify: `MyChannelService.cs`, `IMyChannelService.cs`, `MyChannelTools.cs`
- Test: `tests/PersonalVidIQ.UnitTests/Analytics/RetentionAnalyzerTests.cs`, `TrafficGrouperTests.cs`, `MyChannelServiceTests.cs`

**Interfaces:**
- **Consumes:** Task 4 types; Milestone 7 `IVideoStore.GetVersionsAsync`, `MetadataChangeDetector`.
- **Produces:**
  - `record RetentionPoint(double Ratio, double WatchRatio, double? Relative)`
  - `record RetentionSummary(double? Hook, double HookAtSeconds, IReadOnlyList<(double AtSeconds, double Drop)> BiggestDrops, double? RelativeFirst10Pct, double? RelativeOverall, IReadOnlyList<RetentionPoint> Compact20, bool Looping)`
  - `static RetentionSummary RetentionAnalyzer.Summarize(IReadOnlyList<RetentionPoint> points, double durationSeconds, bool isShort)`
  - `record TrafficSplit(IReadOnlyList<(string Source, long Views, double? AvdSeconds)> Sources, double PackagingShare, double SearchShare, double OtherShare)`
  - `static TrafficSplit TrafficGrouper.Group(IReadOnlyList<(string Source, long Views, double? AvdSeconds)> rows)`. Packaging = `RELATED_VIDEO`, `SUBSCRIBER`, `YT_CHANNEL`, `YT_OTHER_PAGE`, `NOTIFICATION`, `SHORTS` and `BROWSE`-type keys (the builder confirms the exact enum names against Google's dimension docs). Search = `YT_SEARCH`.
  - `IMyChannelService.AnalyzeVideoAsync(string video, string? channel, ct) -> Task<MyVideoAnalysis>`

- [ ] **Step 1: Write failing tests**
  - **Hook:**
    - long-form 600 s → the point nearest 30 s (ratio 0.05);
    - long-form 240 s → at 10% (24 s);
    - Short 60 s → at 25% (15 s).
  - **Drops:** the 3 largest neighbour drops, ignoring the last 5% and ignoring rises; `Looping` is true when any ratio > 1.0.
  - **Compaction:** 100 points become exactly 20, averaged in buckets of 5.
  - **Traffic:** shares sum to 1; empty input gives zero shares and no division error.
  - **Service:**
    - a daily views query uses `dimensions=day` and `filters=video==id`;
    - totals for 48 h, 7 d and 28 d, marked partial when the video is younger;
    - the retention query uses `dimensions=elapsedVideoTimeRatio` and `metrics=audienceWatchRatio,relativeRetentionPerformance`;
    - the search-terms query uses `insightTrafficSourceDetail` with `filters=video==id;insightTrafficSourceType==YT_SEARCH`, `sort=-views` and `maxResults=25`;
    - `subscribedStatus` split;
    - packaging changes: given versions with a title change on day D, daily views and AVD for D-7..D-1 and D..D+6 come from one Analytics day query;
    - Review Focus 4: a video belonging to another connected channel → InvalidInput naming that channel's handle; a video not on any connected channel → InvalidInput.
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** `analyze_my_video(video, channel?)`: "One of your videos in depth: views over time, AVD and % viewed, the retention curve with the hook and biggest drop-offs, traffic sources (packaging vs search) and top search terms, subscribers vs non-subscribers, title and thumbnail changes with real before/after numbers, and CTR from a Studio import if you've imported one. About 1 quota unit + 6 Analytics queries."
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` pass.
- [ ] **Step 5: Commit.** `git commit -m "Add analyze_my_video"`

### Task 6: `compare_my_videos`

**Files:**
- Modify: `MyChannelService.cs`, `IMyChannelService.cs`, `MyChannelTools.cs`
- Create: `src/PersonalVidIQ.Application/DTOs/Analytics/MyVideoComparison.cs`, `src/PersonalVidIQ.Application/Analytics/ComparisonRanker.cs`
- Test: `tests/PersonalVidIQ.UnitTests/Analytics/ComparisonRankerTests.cs`, `MyChannelServiceTests.cs`

**Interfaces:**
- **Consumes:** Tasks 4–5 (`RetentionAnalyzer`, `TrafficGrouper`, `MyVideoRow`, `StudioCtr`).
- **Produces:**
  - `IMyChannelService.CompareVideosAsync(IReadOnlyList<string>? videos, int? latest, string? channel, ct) -> Task<MyVideoComparison>`
  - `static IReadOnlyList<MeasureRanking> ComparisonRanker.Rank(IReadOnlyList<ComparedVideo> rows)`
  - `record MeasureRanking(string Measure, IReadOnlyList<string> OrderedVideoIds, string? Best, string? Worst, IReadOnlyList<string> LeftOut, string? Note)`

- [ ] **Step 1: Write failing tests**
  - Exactly one of `videos` or `latest` (1–10), otherwise InvalidInput.
  - First-7-day window = publish date (Pacific) to +6 days per video; younger than 7 days → `Partial`.
  - Measures: first-7-day views, lifetime views, AVD, % viewed, hook, packaging share, search share, subscribers gained, CTR.
  - **CTR ranking only among videos whose latest import has the same date range as the most common range.** Others are listed in `LeftOut` with a note; with no imports, the CTR measure is absent.
  - Null values are left out of a measure's ranking, never treated as 0.
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** `compare_my_videos(videos?, latest?, channel?)`: "Up to 10 of your videos side by side on packaging and retention: first-7-day views, AVD, % viewed, hook retention, packaging-driven and search share, subscribers gained and imported CTR, ranked on each measure. About 1–3 quota units + 2–3 Analytics queries per video."
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` pass.
- [ ] **Step 5: Commit.** `git commit -m "Add compare_my_videos"`

### Task 7: `import_studio_export`

**Files:**
- Create:
  - `src/PersonalVidIQ.Domain/Entities/StudioImport.cs`
  - `src/PersonalVidIQ.Infrastructure/Persistence/StudioImportStore.cs`
  - `src/PersonalVidIQ.Application/Services/StudioImportService.cs`
  - `src/PersonalVidIQ.Application/Interfaces/IStudioImportService.cs`
  - `src/PersonalVidIQ.Application/Media/StudioExportReader.cs` (parsing)
  - migration `AddStudioImports`
- Modify: `IStudioImportStore` (from Task 4), `MyChannelTools.cs`
- Test: `tests/PersonalVidIQ.IntegrationTests/Persistence/StudioImportStoreTests.cs` and `tests/PersonalVidIQ.UnitTests/Services/StudioImportServiceTests.cs`. **No export-file fixtures**: service tests use a fake `IStudioExportReader` that returns parsed rows.

**Interfaces:**
- **Produces:**
  - Entity `StudioImport { long Id; string ChannelId; string VideoId; double? Impressions; double? CtrPercent; long? Views; double? WatchHours; long? Subscribers; DateOnly RangeStart; DateOnly RangeEnd; DateTimeOffset ImportedAtUtc; string SourceFileName; }`, unique on (ChannelId, VideoId, RangeStart, RangeEnd).
  - `record StudioRow(string? VideoId, string? Title, double? Impressions, double? CtrPercent, long? Views, double? WatchHours, long? Subscribers, bool IsTotal)`
  - `record StudioExport(IReadOnlyList<StudioRow> Rows, DateOnly? Start, DateOnly? End, string? NameFromFile, IReadOnlyList<string> Headers)`
  - `IStudioExportReader.Read(string path) -> StudioExport`. It implements the spec's format section: ZIP read in memory, `Table data.csv` only, RFC 4180 parsing, header matching including older names, range and name from the file name. Throws InvalidInput listing the headers when the impressions/CTR columns are missing.
  - `IStudioImportService.ImportAsync(string path, string? channel, string? video, DateOnly? start, DateOnly? end, ct)`; `ClearAsync(string? channel, ct)`.
  - `IStudioImportStore.LatestForAsync(string channelId, IReadOnlyCollection<string> videoIds, ct) -> Task<IReadOnlyDictionary<string, StudioCtr>>`

- [ ] **Step 1: Write failing tests** (code only; no export files)
  - **Store:** an upsert replaces on the same key; `LatestFor` returns the most recent `ImportedAtUtc` per video; `Clear` deletes only that channel's rows.
  - **Service:**
    - rows with video IDs are imported per video, and the Total row is skipped;
    - Total-only plus `video` given → imported for that video;
    - Total-only with no `video` → title matched exactly (case-insensitive, trimmed) against uploads from `IOwnChannelDataClient`; zero or several matches → InvalidInput asking for `video`;
    - no range from the file and none given → InvalidInput;
    - a path outside the home folder, a non `.zip`/`.csv` file, or one over 10 MB → InvalidInput.
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** Implement the store, service and reader, then wire `StudioCtr` into Tasks 4–6 through `IStudioImportStore`. `import_studio_export(path, channel?, video?, startDate?, endDate?, clear = false)`: "Load a YouTube Studio export (the ZIP from Analytics → Advanced mode → download → CSV, or its Table data.csv) so thumbnail impressions and CTR join your other numbers. Works with single-video and channel-wide exports. 0–3 quota units (3 only when matching a single-video export by title)."
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` pass.
- [ ] **Step 5: Commit.** `git commit -m "Add import_studio_export"`

### Task 8: Collector support for connected channels

**Files:**
- Modify: `src/PersonalVidIQ.Application/Services/CollectionService.cs`
- Test: `tests/PersonalVidIQ.IntegrationTests/Persistence/CollectionServiceTests.cs`

**Interfaces:**
- **Consumes:** `IOwnChannelAuth.ListAsync`, `IOwnChannelDataClient.GetUploadsAsync` / `GetVideosAsync`, `IVideoStore.UpsertAsync`, and the Milestone 7 thumbnail check.

- [ ] **Step 1: Write failing tests**
  - A refresh with one Ok connected channel fetches its latest 50 uploads with the bearer client, upserts metadata (recording versions) and runs thumbnail checks for them.
  - An Expired channel is skipped with a note "<Title>: sign-in ran out; run personalvidiq auth --renew", and the refresh still succeeds.
  - Review Focus 5: a tracked video belonging to a connected channel that the public `videos.list` omits is **not** untracked.
  - A dry run makes no own-channel calls.
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** Run after the existing snapshot work and before the thumbnail phase. Own-channel failures (other than cancellation) become notes.
- [ ] **Step 4: Run tests.** `dotnet build && dotnet test` pass.
- [ ] **Step 5: Commit.** `git commit -m "Refresh connected channels' uploads with the sign-in"`

### Task 9: Docs, tool count, live test

**Files:**
- Modify: `tests/PersonalVidIQ.IntegrationTests/Mcp/StdioServerTests.cs`, `CLAUDE.md`, `DECISIONS.md`, `README.md`, `PRIVACY.md`
- Create: `tests/PersonalVidIQ.IntegrationTests/OAuth/LiveOAuthTests.cs`

- [ ] **Step 1: Tests**
  - `Server_lists_all_31_tools` asserts the count and exact names.
  - A stdio call to `get_my_videos` with nothing connected returns a tool error containing "Sign-in needed".
  - `LiveOAuthTests` is skipped unless `PERSONALVIDIQ_LIVE_OAUTH=1`, and calls `get_my_channel_analytics` for the default channel.
- [ ] **Step 2: Run.** `dotnet test` passes. Live: skip unless the user has signed in.
- [ ] **Step 3: Update docs**
  - **CLAUDE.md:**
    - replace "no … OAuth" in the first paragraph with "a local Google sign-in for the user's own channels (nothing exposed online)";
    - Status: Milestone 8;
    - Commands: `auth` and its flags;
    - MCP tools: 31;
    - Environment: Keychain service name, Testing mode with 7-day sign-ins, and the client in user secrets;
    - Rules: tokens only in the Keychain.
  - **DECISIONS.md:**
    - amend decision #1 (local OAuth now allowed for own channels);
    - decision #13 with the user's choices: Testing mode, approach A, the main channel as default, stored locally, no revenue, no Studio export tests;
    - Milestone 8 notes with the spec's (my call) points as built.
  - **README.md:**
    - a sign-in section covering the Google setup summary, connecting the default channel first and `auth --renew` weekly;
    - the tools table.
  - **PRIVACY.md:** Keychain storage, Studio imports stored locally, `auth --remove`.
- [ ] **Step 4: Commit.** `git commit -m "Milestone 8: docs, tool count, live OAuth test"`
- [ ] **Step 5: Publish:** held for the user's go-ahead, as in Milestone 7.
