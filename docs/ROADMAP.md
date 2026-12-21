# Roadmap: parity with Silo's apps

Feature inventory taken from Silo's Android `FEATURES.md` and the Apple app. Milestones are ordered by what
matters most for watching films and series on a Windows PC.

## Current status

Milestone 1 (the core watch loop) is complete: Veyra 1.0.0. The milestones below are the full parity plan
against Silo's Apple and Android apps.

| Area | State |
|---|---|
| Server connection (address probing, Jellyfin-port detection, setup detection) | Working, tested against a live Silo server |
| Sign-in: password, device code ("sign in with your phone"), token refresh | Working, tested |
| Household profiles, PIN-protected profiles | Working, tested |
| Home (server-defined rows, hero), library grids (sort, genre, A–Z, infinite scroll) | Working, tested at API level |
| Detail pages: movies, series, seasons, episodes, cast, versions, More like this | Working, tested at API level |
| Search (titles and people), person pages | Working, tested at API level |
| Favourites, watchlist, watched, Continue Watching dismissals | Working, tested |
| Playback: direct play / remux / transcode, resume, progress, stop | Working, tested end to end with libmpv |
| Audio and subtitle switching, quality, seek re-anchoring, failure recovery | Working, tested end to end |
| Skip intro/credits, Up Next with countdown, trickplay previews, chapters | Implemented, unit tested |
| Home live refresh over the events socket | Implemented, unit tested |
| Windows UI (WinUI 3) | Mostly tested hands-on on Windows; Up Next, Skip intro and closing the player mid-film still to test |

## Milestone 1: core watch loop (complete, 1.0.0)

- [x] Server connection, address probing, setup detection
- [x] Password sign-in, device-code sign-in, token refresh, sign-out
- [x] Profiles, PIN profiles, saved sessions (DPAPI-encrypted)
- [x] Home rows and hero, library grids (sort, genre, A–Z, infinite scroll)
- [x] Movie, series, season and episode pages; cast; versions; More like this; person pages; search
- [x] Favourites, watchlist, watched, rating API, Continue Watching dismissals
- [x] Playback v3: direct play, remux, transcode, resume, progress heartbeats, stop
- [x] Audio, subtitle and quality switching; seek re-anchoring; failure recovery replans
- [x] Skip intro/credits/recap; Up Next with countdown and "still watching" limit; trickplay; chapters
- [x] Player shortcuts (Space/K, J/L, arrows, F, M, I, S, N, 0–9, media keys)
- [x] Display matching: refresh rate to the video's frame rate and Windows HDR on for HDR videos (both opt-in)
- [x] Hands-on validation of the WinUI app on Windows (Up Next, Skip intro and closing the player mid-film still to be confirmed in everyday use)
- [x] Realtime home refresh over the events WebSocket
- [x] System media controls (media keys, Windows media overlay with title, artwork and timeline) and taskbar thumbnail Play/Pause and Next buttons
- [x] Licence: GPL-3.0-or-later

## Milestone 2: everyday comfort (next)

- LAN discovery (`_silo._tcp`)
- Collections and box sets; watchlist and favourites pages; history
- Release calendar; notifications inbox
- Requests (browse, request, track, "notify me")
- Subtitle search, download and AI translation; subtitle sync
- Shuffle (library, series, season, collection)
- Per-profile playback settings synced with the server's settings API
- Multiple saved servers and accounts
- Installer and auto-update: done early (Velopack: VeyraSetup.exe, updates download in the background from GitHub Releases)

## Milestone 3: beyond video

- Offline downloads (video, audiobooks, books)
- Audiobook player (chapters, speed, sleep timer, bookmarks)
- Ebook, PDF and comic reader
- Watch Party
- Metadata editing and artwork selection for administrators

## Not planned

Server administration stays in Silo's web admin, as in the official apps. Live TV, DVR and IPTV are Silo
non-goals.
