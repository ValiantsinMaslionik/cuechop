# cuesplit

Windows desktop app (WinUI 3 / Windows App SDK, .NET 10, C#) that splits a single-file audio album (FLAC, WAV, MP3, ...) into per-track files using a `.cue` sheet.

Splitting must not change the source format: every output track keeps the same container and codec as its source file. WAV/AIFF PCM can be sliced sample-exactly in managed code; compressed formats go through a user-installed `ffmpeg` (never bundled). Source audio and `.cue` files are never modified in place; output goes to a separate directory.

## Status

Milestone 1 (scaffold + cue parsing + track list UI) is done. The split engine is **not implemented yet**.

## Layout

- `src/CueSplit.Core/` — platform-neutral library (`net10.0`): cue parsing (`CueParser`, `CueSheet`, `CueFile`, `CueTrack`, `CueTime`, `CueParseException`). Must stay UI-free.
- `src/CueSplit/` — WinUI 3 app (unpackaged, self-contained Windows App SDK, x64). `MainWindow` hosts the UI; `TrackItem` is the track list row model.
- `tests/CueSplit.Core.Tests/` — xUnit tests for Core.

## Commands

- Build everything: `dotnet build CueSplit.slnx`
- Run tests: `dotnet test CueSplit.slnx`
- Run the app: `dotnet run --project src/CueSplit`, or start `src/CueSplit/bin/Debug/net10.0-windows10.0.19041.0/win-x64/CueSplit.exe [path\to\album.cue]` (passing a `.cue` path opens it on launch)
- The app accepts a dropped `.cue` file anywhere on the window; a parse error is shown in an `InfoBar` with the 1-based line number.

## Conventions

- Keep cue-sheet parsing separate from audio splitting and from UI code. Core stays testable without a window.
- Cue parsing: read files in their original encoding (UTF-8 with/without BOM, UTF-16 BOM, ANSI fallback, explicit-encoding overload); commands are case-insensitive; strings may be quoted; unknown directives are ignored; validation failures throw `CueParseException` with the 1-based line number.
- WinUI notes: the app project needs `<RuntimeIdentifier>win-x64</RuntimeIdentifier>` for the self-contained Windows App SDK payload (self-contained targets fail with "unsupported Windows architecture" without it). It is unpackaged (`WindowsPackageType=None`), so no MSIX or Visual Studio workload is needed.
- Cover parser edge cases in tests: multi-`FILE` sheets, quoted/unquoted filenames, `INDEX 00`/`INDEX 01`, duplicate/backwards/invalid times, encodings.

## Next: split engine (milestone 2)

- Track N runs from its `INDEX 01` to the next track's start in the same file; the last track runs to end of audio. `INDEX 00` (pregap) handling must be decided before implementing.
- Detect `ffmpeg` on `PATH` or beside the app; show a clear error when it is missing.
- Keep output format identical to the source format; never overwrite sources.
