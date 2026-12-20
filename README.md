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

<!-- Screenshot: add docs/screenshot.png and uncomment.
<p align="center"><img src="docs/screenshot.png" alt="Veyra home screen" width="900"></p>
-->

## Install

Download **VeyraSetup.exe** from the [latest release](../../releases/latest). It installs for your Windows user
(no administrator prompt) and adds Veyra to the Start menu. Requires Windows 10 version 2004 or later, or
Windows 11.

Veyra keeps itself up to date: new versions download in the background and install when you
restart Veyra (Settings → Updates).

Veyra is in early development. See the [roadmap](docs/ROADMAP.md) for what works today and what's next.

## Contributing

Bug reports and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) and
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md). Report security problems privately as described in
[SECURITY.md](SECURITY.md).

## Licence

GPL-3.0-or-later. See [LICENSE](LICENSE).
