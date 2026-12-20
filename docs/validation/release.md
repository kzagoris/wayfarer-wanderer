# Release validation

The first release is driven by `tools/acceptance.py`. The runner executes named
selectors for the shared editor, import, rename, debug, existing projects, new
projects and recovery. It writes a TRX per selector, a log per selector and a
structured `results.json`; any absent, failed or unexpectedly skipped case
returns a nonzero exit status.

```sh
python3 tools/acceptance.py --results artifacts/test-results/acceptance
python3 tools/acceptance.py --only new-projects --app /path/to/installed/WayfarerWanderer
```

Release packaging is staged from a locked build and must be exercised from the
installed location. Windows uses a per-user Velopack installer, macOS uses an
application bundle in a DMG, and Linux ships a self-updating AppImage and a tar archive with an install
script. Record signing status and verify signatures/notarization where
credentials are available; credentials must never enter this runner.

The package inventory includes the host, native Avalonia/Skia/HarfBuzz assets,
theme resources, wrappers/templates, any project-host runtime, semantic server
and debug adapter. Accidental Passenger application/server payloads are
excluded. Every platform report records OS/RID, CPU and memory hardware, SDK and
JDK versions, build-tool versions, cold import, warm reopen, completion latency,
peak memory, executed cases, exclusions and failure logs.

Platform results are added only after the installed application executes the
corresponding selector. The release gate treats a requested selector with no
executed tests as a failure.

## Recorded runs

| Target | Observation | Status |
| --- | --- | --- |
| `win-x64` self-contained publish | Locked restore, publish and payload inventory: 286 files, 28 libraries, 235 runtime assets and zero forbidden C# server/debugger payloads. | Verified 2026-11-18 |
| `win-x64` Velopack package | Built `WayfarerWanderer-win-Setup.exe` and portable archive. The package is unsigned because no signing credentials were supplied. | Verified 2026-11-18 |
| `win-x64` portable install | Extracted portable package executed shared-editor acceptance and the normal headless application mode; 9 editor cases executed and no failures. | Verified 2026-11-18 |
| Maven + Gradle starters | All eight combinations generated, built, ran their JUnit test, launched, and stopped; Boot starters answered their HTTP handler on an ephemeral port. | Verified 2026-11-18 |
| Recent folder lists | `RecentShortcutsTests`: the command line (`WayfarerWanderer.App [FOLDER] [--new-window]`), shortcuts from `recentFolders.json`, the taskbar jump list set and deleted through the shell's COM interfaces, and the recently used xbel written and forgotten. The Dock menu and the installed jump list and KDE list have not been run. | Verified 2026-11-20 (win-x64, unit level) |
| Regression suite | Locked Debug restore and full host/JVM suite: 63 executed, 0 failed. | Verified 2026-11-18 |

macOS, Windows ARM64, Linux and Linux musl remain unverified on this
workstation; their packaging commands are implemented but must be executed on
matching targets before those targets can be marked supported.

## GitHub release

Run the Release workflow manually. Its default rehearsal builds Windows x64 only.
Choose linux-x64, osx-arm64, or all to exercise other packages. Each platform
job only builds and packages, running no tests; it has a 30-minute timeout and retains its downloads for two days. Windows
ships Setup and its Velopack update feed. Linux ships the self-updating AppImage and installable tarball.
The Apple Silicon DMG uses ad hoc signing. The Windows installer is unsigned.

`tools/package-release.py` also packages Windows and Linux off their own
systems: on Linux it builds the Windows Setup, update feed and portable ZIP
through Velopack's `[win]` directive, and on Windows it writes the Linux
archive with executable modes taken from each file's content. The macOS DMG
needs `hdiutil` and `codesign`, so it is built only on macOS, which the Release
workflow's `macos-15` job provides.

To publish, add release notes in `docs/releases/X.Y.Z.md`, match
`Directory.Build.props` to that version, and tag the commit `vX.Y.Z`.
Dispatch Release from that tag with target `all` and publish enabled. After
verifying the packaged files and writing `SHA256SUMS`, the `assemble` job runs
`tools/release-file.py` to write `WayfarerWanderer-release.json` (format `1`:
release tag, each asset name and byte size including `SHA256SUMS`, and the
newest security release up to that version from `docs/releases/`). A release
assembled locally gets the same file from `tools/release-media.py --assemble`,
and `--verify --downloads` refuses a release without a matching one. Update checks
read that manifest through `releases/latest/download/WayfarerWanderer-release.json`
without counting against GitHub's API rate limit, falling back to the API only
when the manifest is missing or unreadable. For notes written from git history,
retries and checking the published downloads, follow the
[wayfarer-release skill](../../.claude/skills/wayfarer-release/SKILL.md).
