# cuesplit

Windows desktop app (WinUI 3 / Windows App SDK, .NET 10, C#) that splits a single-file audio album (FLAC, WAV, MP3, ...) into per-track files using a `.cue` sheet.

Splitting must not change the source format: every output track keeps the same container and codec as its source file. WAV/AIFF PCM is sliced sample-exactly in managed code; compressed formats go through a user-installed `ffmpeg` (never bundled). Source audio and `.cue` files are never modified in place; output goes to a separate directory.

## Status

Milestone 1 (scaffold + cue parsing + track list UI) and Milestone 2 (split engine + split UI) are done. The ffmpeg backend is verified end-to-end against a real install (ffmpeg/ffprobe 9.1 at `D:\apps\ffmpeg-9.1-full_build\bin`, listed in the user registry `PATH` — a process with a stale environment still finds it). All backends embed tags (title, artist, album, album artist, date, genre, track) resolved from the cue sheet with fallback to tags already in the source file.

## Layout

- `src/CueSplit.Core/` — platform-neutral library (`net10.0`). Must stay UI-free.
  - Cue parsing: `CueParser`, `CueSheet`, `CueFile`, `CueTrack`, `CueTime`, `CueIndex`, `CueParseException`.
  - Planning and naming: `SplitPlanner` (ranges per pregap mode, collision-free file names), `TrackFileNameBuilder` (`{track}`, `{track:00}`, `{title}`, `{performer}`, `{album}`), `PregapHandling`, `PlannedTrack`, `SplitPlan`.
  - Orchestration: `SplitService` (pre-flight validation, backend selection, probing, metadata resolution, per-track results, progress), `SplitOptions`, `SplitProgress`, `SplitResult`, `SplitTrackResult`.
  - Audio backends (`CueSplit.Core.Audio`): `IAudioSplitter`, `AudioSourceInfo` (carries source file `Tags`), `TrackMetadata`, `AudioSplitException`, `AudioTags` (canonical tag names/normalization).
    - `PcmAudioSplitter` (+ `Pcm/`): managed, sample-exact WAV (`PCM`, `IEEE_FLOAT`, extensible PCM/float) and AIFF/AIFC (`NONE`, `sowt`). RF64 and compressed WAV/AIFF are rejected here so ffmpeg can handle them. Writes tags as a WAV `LIST INFO` chunk (`INAM`, `IART`, `IPRD`, `ICRD`, `IGNR`, `IPRT`) and an AIFF `ID3 ` chunk (ID3v2.4, UTF-8); reads tags from the same chunks plus AIFF `NAME`/`AUTH`/`ANNO` and WAV/AIFF ID3v2.2–2.4.
    - `FfmpegAudioSplitter`, `FfmpegLocator`, `FfmpegTools`, `Ffmpeg/IProcessRunner`, `Ffmpeg/SystemProcessRunner`: catch-all backend for compressed formats. `ProbeAsync` asks ffprobe for `format_tags`/`stream_tags` so source-file tags are available for fallback.
- `src/CueSplit/` — WinUI 3 app (unpackaged, self-contained Windows App SDK, x64). `MainWindow` hosts the cue loading, options (output folder, pregap mode, overwrite), Split/Cancel, and track list UI; `TrackItem` is the observable track list row model.
- `tests/CueSplit.Core.Tests/` — xUnit tests for Core. Test classes per component plus `SplitServiceTests` (fake + real PCM end-to-end) and `FfmpegIntegrationTests` (real ffmpeg; returns immediately when `FfmpegLocator.Locate()` is `null`).

## Commands

- Build everything: `dotnet build CueSplit.slnx`
- Run tests: `dotnet test CueSplit.slnx`
- Run the app: `dotnet run --project src/CueSplit`, or start `src/CueSplit/bin/Debug/net10.0-windows10.0.19041.0/win-x64/CueSplit.exe [path\to\album.cue]` (passing a `.cue` path opens it on launch)
- Publish single-file exe (no .NET runtime install needed): `dotnet publish src/CueSplit/CueSplit.csproj -p:PublishProfile=SingleFile-win-x64` → `src/CueSplit/bin/publish/win-x64-singlefile/CueSplit.exe` (self-contained Release build, ~92 MB; profile is `src/CueSplit/Properties/PublishProfiles/SingleFile-win-x64.pubxml`)
- The app accepts a dropped `.cue` file anywhere on the window; a parse error is shown in an `InfoBar` with the 1-based line number.
- UI smoke checks can be driven with PowerShell UI Automation (`System.Windows.Automation`: find controls by `AutomationId`, e.g. `SplitButton`, `BrowseButton`, `PregapCombo`, and invoke the button) after launching the exe with a generated WAV + cue in a temp folder.

## Conventions

- Keep cue-sheet parsing separate from audio splitting and from UI code. Core stays testable without a window.
- Cue parsing: read files in their original encoding (UTF-8 with/without BOM, UTF-16 BOM, ANSI fallback, explicit-encoding overload); commands are case-insensitive; strings may be quoted; unknown directives are ignored; validation failures throw `CueParseException` with the 1-based line number.
- Split semantics: track N runs from its `INDEX 01` to the next track's start in the same file; the last track runs to end of audio. Pregap modes: `AppendToPreviousTrack` (default, track ends at next `INDEX 01`), `PrependToNextTrack` (track starts at its `INDEX 00` if present), `RemoveGaps` (track ends at next `INDEX 00` if present). Multi-`FILE` sheets reset times per file. Non-audio tracks (e.g. `MODE1/2352`) are skipped.
- `SplitService` pre-flight (before writing anything): cue/source existence, backend available (`PcmAudioSplitter` first, then ffmpeg if located), probe each distinct source once, ranges inside the audio, protected inputs, duplicate outputs, existing outputs unless `OverwriteExisting`. Per-track write failures are recorded in `SplitResult` and the run continues; cancellation throws `OperationCanceledException`.
- Output names: `TrackFileNameBuilder` sanitizes Windows-invalid characters, reserved device names, trailing dots/spaces, and truncates to 150 chars; planner resolves case-insensitive collisions with ` (2)`, ` (3)`, ... before the extension. Extension comes from the source file name, else from the cue `FILE` type. `{album}`/`{title}`/`{performer}` use resolved values (album title, `Track NN` fallback, album-performer fallback); file names do not use source-file tag fallback.
- Tags: metadata written per track is title (cue track title, `Track NN` fallback; source `title` only when the source holds a single track), artist (cue track performer → sheet performer → source `artist`/`album_artist`), album (sheet title → source `album`), album artist (sheet performer → source `album_artist`/`artist`), genre (`REM GENRE` → source `genre`), date (`REM DATE` → source `date`), track `NN/TT`. Cue values always win over source tags. WAV cannot store album artist in RIFF INFO; AIFF and ffmpeg formats can.
- ffmpeg backend: `flac`/`alac`/`wavpack`/`tta` are re-encoded to the same codec (lossless, sample-accurate); frame formats (`mp3`, `aac`, `opus`, `vorbis`, `ac3`, `eac3`, `ape`, `mpc`, wma family, ...) are stream-copied (cuts snap to MPEG frame boundaries, so tracks can run up to ~one frame ≈ 26 ms long/short; expected). Unknown codecs throw `AudioSplitException`. Output format is inferred by ffmpeg from the output extension. `FfmpegLocator.Locate()` searches the app directory then `PATH` — the current process PATH merged with the user and machine `PATH` from the registry, so tools installed after the process started are still found — for a directory containing both `ffmpeg.exe` and `ffprobe.exe`; when missing, non-PCM sources fail with a clear "needs ffmpeg" message. When spawning ffmpeg from tests or code without a console, pass `-nostdin` (closed stdin otherwise makes ffmpeg quit early).
- WinUI notes: the app project needs `<RuntimeIdentifier>win-x64</RuntimeIdentifier>` for the self-contained Windows App SDK payload (self-contained targets fail with "unsupported Windows architecture" without it). It is unpackaged (`WindowsPackageType=None`), so no MSIX or Visual Studio workload is needed. The window uses a custom `TitleBar` control (`ExtendsContentIntoTitleBar` + `SetTitleBar(AppTitleBar)`) so the title bar blends with the Mica backdrop and follows the light/dark app theme; `AppTitleBar.Title` mirrors `Window.Title`. Single-file publish additionally requires `EnableMsixTooling=true` (embeds `resources.pri`), `IncludeAllContentForSelfExtract=true` (DLL SxS redirection), and `IncludeNativeLibrariesForSelfExtract=true`; the publish profile sets these, disables symbols, and excludes referenced-project PDBs so the publish folder holds only `CueSplit.exe`. Native libraries self-extract to `%TEMP%\.net\CueSplit` on launch.
- Cover parser/splitter edge cases in tests: multi-`FILE` sheets, quoted/unquoted filenames, `INDEX 00`/`INDEX 01`, duplicate/backwards/invalid times, encodings, AIFF/AIFC, float/extensible WAV, odd chunk padding, compressed WAV/AIFF rejection, ffmpeg argument/progress/error handling.

## Possible next steps

- UI polish: custom name template field, recent files, open output folder after split.
- Pregap-mode selection coverage in UI smoke tests (planner modes are unit-tested).
