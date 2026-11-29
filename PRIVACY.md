# PersonalVidIQ privacy policy

Last updated: 2026-11-29 (own-channel sign-in)

PersonalVidIQ is a personal, open-source YouTube research tool. It runs entirely on the computer of the person using it, as a local server that only Claude (Claude Desktop or Claude Code) on that same computer talks to. There is no PersonalVidIQ website, cloud service, account system or analytics. The developers of PersonalVidIQ never receive any data from it.

## What data it uses

- **Public YouTube data**, through the YouTube Data API with the user's own API key: public video, channel, comment and search information.
- **Public video captions and still frames**, read with yt-dlp and ffmpeg for videos the user asks about.
- **The user's own YouTube channel data**, only if the user chooses to sign in with Google. PersonalVidIQ asks for read-only access (`youtube.readonly` and `yt-analytics.readonly`) to show the user their own channel's analytics.

## Where it is stored and for how long

Everything stays on the user's own computer:

- Public statistics (views, likes, subscribers) are stored in a local PostgreSQL database and deleted after at most 30 days, as the YouTube API Developer Policies require.
- Transcripts are cached locally for up to 7 days. Video frames and other temporary files are deleted as soon as each request finishes.
- Comments are never stored.
- If the user signs in with Google, each channel's sign-in token is stored in the macOS Keychain on their computer, never in files or the database, and is used only to fetch that channel's own data. Channel analytics are fetched when asked and not stored.
- YouTube Studio exports the user chooses to import are stored in the local database until replaced or cleared.

## Sharing

PersonalVidIQ does not sell, share or send user data to anyone. Data goes only to the Claude app on the same computer, which shows it to the user who asked for it. Claude's own privacy terms apply to what the user does in Claude.

PersonalVidIQ's use and transfer of information received from Google APIs adheres to the [Google API Services User Data Policy](https://developers.google.com/terms/api-services-user-data-policy), including the Limited Use requirements.

## YouTube and Google

PersonalVidIQ uses YouTube API Services. By using it, users agree to the [YouTube Terms of Service](https://www.youtube.com/t/terms). Google's handling of data is covered by the [Google Privacy Policy](https://policies.google.com/privacy).

## Removing access and data

- Revoke PersonalVidIQ's access to a Google account at any time at [Google account permissions](https://myaccount.google.com/permissions), or run `personalvidiq auth --remove @handle`, which revokes the sign-in and deletes it from the Keychain.
- Delete locally stored data by dropping the local `personalvidiq` database, or by deleting the stored sign-in token.

## Contact

Questions about this policy: open an issue at https://github.com/amahdavid/PersonalVidIQ/issues.
