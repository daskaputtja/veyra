# Developing Veyra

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

Architecture notes are in [ARCHITECTURE.md](ARCHITECTURE.md).

## Releasing

Push a version tag (`git tag v0.3.0 && git push origin v0.3.0`) or run **Actions → Release** with a version.
The Release workflow builds, smoke-tests and packages Veyra with [Velopack](https://velopack.io) and publishes
it to this repository's Releases. Installed copies read the public releases directly, so no token or secret is
needed.

Every push also builds a portable zip in **Actions → CI** for testing.
