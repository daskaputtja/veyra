<p align="center"><img src="src/Veyra.App/Assets/VeyraTile.png" width="96" alt="Veyra"></p>

<h1 align="center">Veyra</h1>
<p align="center">A native Windows client for the <a href="https://github.com/Silo-Server/silo-server">Silo</a> self-hosted media server.</p>

---

Veyra is built for Silo specifically. It speaks Silo's native `/api/v2` and playback protocol v3 rather than the
Jellyfin-compatibility API, follows Silo's design language (OLED black, monochrome chrome, colour only from
artwork), and plays through **libmpv**, so almost everything plays directly from the original file: HEVC, AV1,
VP9, HDR10, HDR10+, HLG and Dolby Vision (tone-mapped by libplacebo), every audio codec with optional
bitstream passthrough, and ASS/SSA, PGS and VobSub subtitles with full styling.

> Veyra is an independent project. It is not made, endorsed or supported by Silo Media L.L.C.
> "Silo" is their trademark and is used here only to say what Veyra works with.

## Status

Milestone 1 (the core watch loop) is in progress. See [docs/ROADMAP.md](docs/ROADMAP.md) for the full parity
plan against Silo's Apple and Android apps.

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
| Windows UI (WinUI 3) | Built by CI on Windows; needs hands-on testing |

## Install

Download **VeyraSetup.exe** from the latest [release](../../releases). It installs for your Windows user
(no administrator prompt), adds Veyra to the Start menu and keeps itself up to date: new versions
download in the background and install when you restart Veyra (Settings → Updates).

To publish a release, push a version tag (`git tag v0.3.0 && git push origin v0.3.0`). The Release
workflow builds, smoke-tests and packages Veyra with [Velopack](https://velopack.io). It needs the
repository secret `VEYRA_UPDATE_TOKEN`: a fine-grained token with read-only *Contents* access to this
repository only, which installed copies use to read releases.

Every push also builds a portable zip in **Actions → CI** for testing.

## Building

Requirements: Windows 10 19041+ or Windows 11, the .NET 10 SDK, and PowerShell 7.

```powershell
./scripts/fetch-libmpv.ps1        # downloads libmpv-2.dll (needs the GitHub CLI and 7-Zip)
dotnet build src/Veyra.App -r win-x64 -p:Platform=x64
```

On Linux or macOS you can work on everything except the XAML:

```bash
dotnet test tests/Veyra.Core.Tests     # API client, auth, playback protocol, subtitle rules
dotnet test tests/Veyra.Mpv.Tests      # needs libmpv and ffmpeg
tools/check-app-csharp.sh              # type-checks the WinUI app's C# without the XAML compiler
```

`tests/Veyra.Windows.Tests` covers the player's native video window and only does anything on Windows.

Integration tests run against a real Silo server when `VEYRA_LIVE_SERVER` is set (see
`tests/Veyra.Integration.Tests`).

## Layout

| Project | Purpose |
|---|---|
| `src/Veyra.Core` | Silo API v2 client, sign-in and token lifecycle, catalog, playback protocol v3 |
| `src/Veyra.Mpv` | Bindings for libmpv's client API |
| `src/Veyra.Presentation` | App session and view models (platform-neutral, testable anywhere) |
| `src/Veyra.App` | WinUI 3 app: pages, theme, player window |
| `tests/*` | Unit tests, libmpv tests and live end-to-end tests |

Architecture notes are in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Licence

Veyra is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any
later version. See [LICENSE](LICENSE).

Veyra is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied
warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. Release builds bundle libmpv and FFmpeg, which
are also GPL-licensed.
