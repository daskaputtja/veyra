# Security policy

## Reporting a vulnerability

Please do not open a public issue for security problems. Report them privately through GitHub's
**Security → Report a vulnerability** on this repository, and include:

- what the problem is and what an attacker could do with it,
- the Veyra version (shown in Settings) and Windows version,
- steps to reproduce, if you have them.

You should get a reply within a week. Fixes ship as a normal Veyra update, and the report is credited in the
release notes unless you ask otherwise.

## Scope

In scope: the Veyra app, its installer and updater, and how it stores and sends your Silo credentials
(saved sessions are encrypted with Windows DPAPI for your Windows user).

Out of scope: vulnerabilities in the Silo server itself (report those to the Silo project), and in libmpv or
FFmpeg (report those upstream; Veyra will pick up fixed builds).
