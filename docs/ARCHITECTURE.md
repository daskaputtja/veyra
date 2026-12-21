# Veyra architecture

## Principles

1. **Silo-native.** Veyra talks to Silo's `/api/v2` and playback protocol v3, the same contracts the official
   Apple and Android apps use. Wire shapes come from Silo's OpenAPI contract and are checked against a live server.
2. **Direct play first.** libmpv decodes almost anything, so Veyra advertises a broad `declared` capability profile
   plus two validated claims on `original_http`:
   `client_managed_dynamic_range_v1` (mpv/libplacebo tone-maps HDR and Dolby Vision itself) and
   `client_selected_audio_track_v1` (mpv picks any audio track without a server remux).
   The server only adapts for bitrate caps, quality choices or burn-in.
3. **Testable without Windows.** Everything except XAML lives in projects that build and test on Linux,
   including real libmpv playback against a real Silo server.

## Layers

```
Veyra.App (WinUI 3)            pages, theme, player window, Win32 video surface, DPAPI storage
  └─ Veyra.Presentation        AppSession, view models, MpvVideoEngine (IVideoEngine → libmpv)
       ├─ Veyra.Core           SiloClient, AuthService, CatalogService, PlaybackController, SubtitleResolver
       └─ Veyra.Mpv            libmpv client API bindings
```

## Key decisions

| Decision | Why |
|---|---|
| Signed `st` stream URLs, not header-authenticated media | mpv needs no credentials, and a refreshed access token can't break an open stream. Subtitle sidecars, which carry no `st`, are fetched by the app with its own credentials and handed to mpv as local files. |
| Subtitle defaults resolved client-side with a port of Silo's web resolver | Silo makes clients pick the default subtitle. Veyra's port passes all 15 cases of Silo's own `subtitle-selection-conformance.json`, which CI runs. |
| Proactive and reactive single-flight token refresh | Same rules as the official clients: refresh shortly before expiry, refresh once and retry on 401, and sign out only when the server refuses a refresh. |
| Video in a native window, controls in a transparent owned WinUI window | mpv keeps its own D3D11 swap chain (best quality, HDR output, no copies). WinUI's XAML can't draw over a child HWND, so the controls window is owned by the video window and always sits directly above it. |
| Display matching before load, restore after teardown | Refresh rate and Windows HDR are switched from the plan (source frame rate, effective dynamic range) before mpv opens the stream, so mpv never sees a mid-playback swap-chain change, then a short settle wait covers the TV's resync. They are put back only after mpv and the video window are gone (and on process exit as a safety net), so nothing touches the window teardown order that the close-crash fix depends on. Modes use `CDS_FULLSCREEN`, so the desktop mode in the registry is never changed; HDR is turned off only if Veyra turned it on. |
| Home refreshes from Silo's events socket | Veyra declares `user_state` and `catalog` on `/api/v2/events/ws` (single-use ticket per connection, Silo's web reconnect rules and close codes). Events carry ids, not rows, so a relevant one schedules a re-read of the Home sections: 600 ms after a playback stops, 1 s after watched/favourite/watchlist changes, 3 s after new titles, 30 s for heartbeats from a playback still running elsewhere. A pending re-read is only ever brought forward, so a stream of events can't postpone it. Changed rows are swapped in place by id, so the page doesn't flash. Without the socket (older server, network trouble) an open Home is re-read every 2 minutes instead, and after a reconnect it re-reads once to catch what it missed. |
| Unpackaged, self-contained | No Store and no runtime prerequisites. Velopack's VeyraSetup.exe installs per user and handles updates. |
| Name "Veyra" and its own mark | Silo's trademark policy reserves "Silo" names and its logo for official apps. |

## Verification

| What | How |
|---|---|
| HTTP client, auth, catalog, playback protocol | `Veyra.Core.Tests`: scripted fake server |
| Subtitle default rules | Silo's conformance file (CI) |
| libmpv bindings | `Veyra.Mpv.Tests`: real libmpv, generated media |
| End to end | `Veyra.Integration.Tests`: real Silo server built from source, real libmpv |
| Player video surface (Win32 window ownership) | `Veyra.Windows.Tests`: real windows, Windows CI only |
| WinUI C# | `tools/check-app-csharp.sh` on Linux; full XAML build on Windows CI |
| WinUI visuals and the player window | **Hands-on testing on Windows** (not automated yet) |
