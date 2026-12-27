# cuesplit

Windows desktop app that splits a single-file audio album (FLAC, WAV, MP3, …) into per-track files using a `.cue` sheet. Built with WinUI 3 / Windows App SDK on .NET 10 (C#).

Splitting never changes the source format: every output track keeps the same container and codec as its source file. WAV/AIFF PCM is sliced **sample-exactly** in managed code; compressed formats go through a user-installed `ffmpeg` (never bundled). Source audio and `.cue` files are never modified in place.

## Features

- Open a cue sheet by dialog, drag & drop, command line, or the **Recent** list (`%LOCALAPPDATA%\CueSplit\recent.txt`).
- Track list with titles, performers, and start times; parse errors shown with the 1-based line number.
- **Pregap handling**: keep `INDEX 00` with the previous track (gapless), prepend it to the next track, or remove it.
- **Name template** for output files: `{track}`, `{track:00}`, `{title}`, `{performer}`, `{album}` with a live preview of the first output file. Default: `{track:00} - {title}`.
- **Tags** embedded in every output (title, artist, album, album artist, date, genre, track), resolved from the cue sheet with fallback to tags already in the source file.
- **Batch mode**: select or drop several `.cue` sheets to queue them; each splits into its own folder next to its cue. By default a single album's tracks are also written next to its cue.
- **Integrity verification**: lossless cuts (PCM WAV/AIFF and FLAC/ALAC/WavPack/TTA re-encodes) are verified sample-exact after writing — verified tracks show `Done ✓`. Stream-copied frame formats (MP3, AAC, Opus, …) are not verifiable and show `Done` (their cuts snap to frame boundaries, up to ~1 frame ≈ 26 ms off; expected).
- Progress per track, per-track results, cancellation, and an **Open folder** button after a run.

## Requirements

- Windows 10 1809+ / 11, x64.
- The published exe is **fully self-contained**: the .NET runtime and the Windows App SDK are bundled and compressed into the single `CueSplit.exe` — no runtime install needed.
- `ffmpeg` is only required for compressed formats (FLAC, MP3, AAC, …). Install it and make sure `ffmpeg.exe` and `ffprobe.exe` are on `PATH` (or next to `CueSplit.exe`). WAV/AIFF PCM works without it.

## Download / run

Publish the standard build (a single self-contained `CueSplit.exe`):

```powershell
dotnet publish src/CueSplit/CueSplit.csproj -p:PublishProfile=Standard-win-x64
```

- `src/CueSplit/bin/publish/win-x64/CueSplit.exe` — the only published file (~71 MB, compressed; no install needed).
- `src/CueSplit/bin/publish/CueSplit-<version>-win-x64.zip` — a zip containing just that exe (what CI uploads).

Every CI build is versioned **`YYMM.NN`**: last two digits of the year, two-digit month, and the sequential build number within that month (01, 02, …). The version is stamped into the exe (`FileVersion YY.MM.NN.NN`, `ProductVersion YYMM.NN`) and into the zip/artifact name.

Launch with a cue sheet to open it directly: `CueSplit.exe path\to\album.cue` (several paths start a batch).

## Development

```powershell
dotnet build CueSplit.slnx   # build everything (0 warnings)
dotnet test CueSplit.slnx    # unit + integration tests (real ffmpeg tests skip when not installed)
dotnet run --project src/CueSplit
```

Design and architecture are documented in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — read it before making structural changes.

## CI/CD

- **PR check** (`.github/workflows/pr-check.yml`) runs on every pull request to `main`: Release build + the full test suite (with a real ffmpeg installed so the backend integration tests run). No publishing, and no build numbers are consumed by PR checks.
- **Release** (`.github/workflows/release.yml`) runs after a merge to `main` (or manually via `workflow_dispatch`): it computes the build number `YYMM.NN`, builds, tests, publishes the self-contained exe, and uploads **one artifact** — `CueSplit-YYMM.NN-win-x64` (the zip containing the single exe). `NN` increases only for **successful release builds**; failed releases and PR checks do not consume numbers.
- `main` is protected: direct pushes are rejected (admins included), every change goes through a dev branch + pull request, **every pull request must be approved by the repository owner**, and merging is disabled while the PR check fails or the approval is missing.

Layout:

- `src/CueSplit.Core/` — platform-neutral library: cue parsing, split planning/naming, `SplitService` orchestration, PCM and ffmpeg audio backends, `RecentFiles`.
- `src/CueSplit/` — the WinUI 3 app.
- `tests/CueSplit.Core.Tests/` — xUnit tests for Core.
- `tests/UiSmoke/run-ui-smoke.ps1` — end-to-end UI Automation smoke suite (single cue, name template, recents, pregap modes, multi-FILE sheets, batch, ffmpeg formats, verification):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests\UiSmoke\run-ui-smoke.ps1 -Exe <path\to\CueSplit.exe>
```
