# Contributing to Veyra

Thanks for helping. A few things make changes easy to accept:

- **Open an issue first** for anything bigger than a small fix, so we can agree on the approach before you
  spend time on it. Check [docs/ROADMAP.md](docs/ROADMAP.md) for what is planned.
- **Keep pull requests focused**: one change per PR, with a short description of what it does and how you
  tested it.
- **Tests must pass.** CI runs the core and libmpv tests on Linux and builds and smoke-tests the app on
  Windows. See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for running them locally. New behaviour in `Veyra.Core` or
  `Veyra.Presentation` should come with unit tests.
- **Warnings are errors.** The build uses the latest recommended analysers with `TreatWarningsAsErrors`.
- **Silo-native.** Veyra talks to Silo's `/api/v2`, not the Jellyfin-compatibility API. See
  [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
- **No secrets in commits.** Live-server tests read their address and credentials from environment variables
  (`VEYRA_LIVE_SERVER`, `VEYRA_LIVE_USER`, `VEYRA_LIVE_PASSWORD`); never hard-code them.

Security problems go through [SECURITY.md](SECURITY.md), not public issues.
