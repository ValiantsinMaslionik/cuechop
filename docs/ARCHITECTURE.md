# CueChop — Design & Architecture Spec

This document is the authoritative description of how CueChop is designed and built. It is the base for future updates and improvements: before changing behavior, update this spec (and `AGENTS.md`) in the same change set.

Related documents:

- `README.md` — user-facing overview, download, and usage.
- `AGENTS.md` — working conventions, commands, and component notes for agents.

---

## 1. Purpose & scope

CueChop is a Windows desktop app plus a cross-platform command-line tool that split a single-file audio album (FLAC, WAV, AIFF, MP3, …) into per-track files using a `.cue` sheet. Both front ends run the same Core pipeline; the CLI adds no splitting logic of its own.

**Hard requirements (non-negotiable invariants):**

1. **Format preservation** — every output track keeps the same container and codec as its source file. Splitting never transcodes to a different format.
2. **Sample accuracy** — WAV/AIFF PCM is sliced sample-exactly in managed code; lossless compressed formats (FLAC, ALAC, WavPack, TTA) are re-encoded to themselves so cuts are sample-exact; frame-oriented formats (MP3, AAC, Opus, …) are stream-copied and cut at frame boundaries (up to ±1 frame, ≈ 26 ms).
3. **Sources are immutable** — source audio and `.cue` files are never modified or overwritten in place. Output goes to a separate directory (by default the cue's own directory).
4. **No bundled ffmpeg** — compressed formats go through a *user-installed* `ffmpeg`/`ffprobe` pair, located at runtime.

---

## 2. High-level architecture

```
┌────────────────────────────────┐  ┌────────────────────────────┐
│ src/CueChop                    │  │ src/CueChop.Cli            │
│  (WinUI 3 app,                 │  │  (console app, net10.0,    │
│   net10.0-windows10.0.19041.0) │  │   cross-platform)          │
│  MainWindow.xaml(.cs)          │  │  CueChopCli.RunAsync       │
│  TrackItem.cs                  │  │  System.CommandLine parsing│
│  Assets/cuechop.ico            │  │                            │
└───────────────┬────────────────┘  └──────────────┬─────────────┘
                │ references                       │ references
┌───────────────▼──────────────────────────────────▼─────────────┐
│ src/CueChop.Core  (platform-neutral library, net10.0)          │
│  Cue model & parser    CueParser, CueSheet, CueFile, CueTrack  │
│  Planning & naming     SplitPlanner, TrackFileNameBuilder      │
│  Orchestration         SplitService, SplitOptions, SplitResult │
│  Audio backends        IAudioSplitter, PCM + ffmpeg backends   │
└──────────────────────────────┬─────────────────────────────────┘
                               │ tested by
┌──────────────────────────────▼─────────────────────────────────┐
│ tests/CueChop.Core.Tests    xUnit unit + integration tests     │
│ tests/CueChop.Cli.Tests     xUnit CLI tests (in-process)       │
│ tests/UiSmoke               PowerShell UI Automation smoke     │
└────────────────────────────────────────────────────────────────┘
```

**Dependency rules**

- `CueChop.Core` is UI-free and platform-neutral (`net10.0`). It never references WinUI, Windows App SDK, or any UI package. Everything in it must be testable without a window.
- `CueChop` (the app) depends only on `CueChop.Core`, `Microsoft.WindowsAppSDK.WinUI`, and `Microsoft.WindowsAppSDK.DWrite`.
- `CueChop.Cli` depends only on `CueChop.Core` and `System.CommandLine` — nothing Windows-specific.
- The app owns all UI, settings persistence paths, and process/Explorer launching. Core owns all audio, parsing, planning, and orchestration logic. The CLI is a thin argument-to-`SplitOptions` mapping; it adds no splitting logic.

---

## 3. Solution layout

```
CueChop.slnx
├── src/CueChop.Core/
│   ├── CueParser.cs, CueSheet.cs, CueFile.cs, CueTrack.cs, CueIndex.cs,
│   │   CueTime.cs, CueParseException.cs           # cue model & parsing
│   ├── SplitPlanner.cs, PlannedTrack.cs, SplitPlan.cs,
│   │   PregapHandling.cs, TrackFileNameBuilder.cs  # planning & naming
│   ├── SplitService.cs, SplitOptions.cs, SplitProgress.cs,
│   │   SplitTrackPhase.cs, SplitResult.cs          # orchestration
│   └── Audio/
│       ├── IAudioSplitter.cs, AudioSourceInfo.cs, TrackMetadata.cs,
│       │   AudioSplitException.cs, AudioTags.cs
│       ├── PcmAudioSplitter.cs
│       ├── Pcm/        PcmHeaderReader, PcmFormat, PcmFileWriter,
│       │               RiffInfo, Id3v2Tag, PcmPayloadComparer
│       ├── FfmpegAudioSplitter.cs, FfmpegLocator.cs, FfmpegTools.cs,
│       │   MacLocator.cs, ApeExtradata.cs, ApeTagWriter.cs, StagedOutput.cs, ExecutableLocator.cs
│       └── Ffmpeg/     IProcessRunner, SystemProcessRunner
├── src/CueChop/
│   ├── App.xaml(.cs), MainWindow.xaml(.cs), TrackItem.cs, Program.cs
│   ├── Assets/cuechop.ico, cuechop-icon.png
│   └── Properties/PublishProfiles/Standard-win-x64.pubxml
├── src/CueChop.Cli/                     # console host (net10.0, cross-platform)
│   ├── CueChopCli.cs                    # RunAsync: args → SplitOptions → SplitService
│   └── Program.cs                       # entry point, exit codes, Ctrl+C
├── tests/CueChop.Core.Tests/          # xUnit, per-component classes
├── tests/CueChop.Cli.Tests/           # xUnit CLI tests (in-process)
├── tests/UiSmoke/run-ui-smoke.ps1      # UI Automation smoke suite
├── .signpath/artifact-configurations/default.xml  # SignPath signing config
├── docs/ARCHITECTURE.md                # this document
├── docs/CODE_SIGNING.md                # code signing policy + SignPath setup
├── README.md, AGENTS.md
```

---

## 4. Core library design

### 4.1 Cue model & parsing

**Model** (`CueSheet`, `CueFile`, `CueTrack`, `CueIndex`, `CueTime`)

- `CueSheet`: album-level metadata (`Title`, `Performer`, `Songwriter`, `Catalog`, `Genre`/`Date`/`Comment`/`DiscId` from `REM` entries, all `REM` key/values) plus the ordered `Files` list. `Tracks` flattens all files; `TrackCount` sums them.
- `CueFile`: one `FILE` section — `Name` (exactly as written; may be relative) and `Type` (e.g. `WAVE`, `MP3`, `FLAC`), plus its `Tracks`.
- `CueTrack`: `Number` (1–99), `TrackMode` (`AUDIO` or a CD-ROM mode; `IsAudio` is `AUDIO` case-insensitively), `Title`, `Performer`, `Songwriter`, `Isrc`, `Flags`, all `Indexes`, `Index00` (nullable), `Start` (from `INDEX 01`), and parsed-but-not-split `Pregap`/`Postgap` commands.
- `CueTime`: `readonly record struct` in `mm:ss:ff`, 75 frames/second (1 frame = 1/75 s = 588 samples at 44.1 kHz). Minutes are not wrapped at 60. Compare/order via `TotalFrames`; conversion via `ToTimeSpan()`.

**Parser** (`CueParser`)

- Entry points: `ParseFile(path)` (auto-detect encoding), `ParseFile(path, encoding)`, `Parse(text)`.
- Encoding detection: UTF-8 BOM, UTF-16 LE/BE BOM, then strict UTF-8 with a fallback to the system ANSI code page (registered via `CodePagesEncodingProvider`), then Latin-1.
- Rules: keywords are case-insensitive; string values may be double-quoted (one surrounding pair); unknown directives are ignored (slightly non-standard sheets still load); `FILE` without a type defaults to `WAVE`; unquoted file names accept a trailing type token only when it looks like one (ASCII letters/digits, 2–10 chars).
- Album-level fields (`TITLE`, `PERFORMER`, `SONGWRITER`, `CATALOG`, `REM`) are only recognized before the first `FILE`; inside a `TRACK`, they apply to the track. `REM` inside a track is ignored.
- Validation failures throw `CueParseException` carrying the **1-based line number**: no `FILE` entries; `FILE` without tracks; `TRACK` before any `FILE` or out of order (a track must start after the previous track in the same file); `TRACK` number outside 1–99; `INDEX` outside 0–99, duplicate index numbers, `INDEX 00` after `INDEX 01`, missing/invalid `mm:ss:ff` times; a track without `INDEX 01`.
- Multi-`FILE` sheets are fully supported; track start ordering is enforced per file, so times reset at each `FILE`.

### 4.2 Planning & naming

**Split semantics.** Track N runs from its `INDEX 01` to the next track's start in the same file; the last track in a file runs to end of audio. `INDEX 00`/pregap audio between tracks is assigned by `PregapHandling`:

| Mode | Track N ends at | Track N starts at |
|---|---|---|
| `AppendToPreviousTrack` (default) | next track's `INDEX 01` | own `INDEX 01` |
| `PrependToNextTrack` | next track's `INDEX 01` | own `INDEX 00` (or `INDEX 01` if absent) |
| `RemoveGaps` | next track's `INDEX 00` (or `INDEX 01`) | own `INDEX 01` |

`PREGAP`/`POSTGAP` commands (silence not present in the source file) are parsed and exposed on `CueTrack` but are not applied to ranges.

**`SplitPlanner.CreatePlan(sheet, pregap, nameTemplate)`** (pure, no I/O)

- One `PlannedTrack` per cue track, in sheet order, including non-audio tracks (the service filters them later).
- Computes `Start`/`End` per the table above; `End == null` means "to end of audio". Throws `InvalidOperationException` when a track would end before it starts (e.g. a next-track `INDEX 00` earlier than this track's start).
- Resolves each track's display `Title` (`Track NN` fallback) and `Performer` (track performer → album performer → empty).
- Builds output names via `TrackFileNameBuilder`, then makes them unique with case-insensitive ` (2)`, ` (3)`, … suffixes before the extension.
- Output extension comes from the source file name in the sheet, else from a `FILE`-type map (`WAVE→.wav`, `MP3→.mp3`, `FLAC→.flac`, `AIFF→.aiff`, `AIFC→.aif`, `OGG→.ogg`, `OPUS→.opus`, `APE→.ape`, `WAVPACK/WV→.wv`, `M4A/MP4→.m4a`, `BINARY→.bin`, unknown → `.wav`).

**`TrackFileNameBuilder`**

- `DefaultTemplate` = `"{track:00} - {title}"`.
- Tokens: `{track}`, `{track:00}` (zero-padded to the given width), `{title}`, `{performer}`, `{album}`. Unknown tokens stay literal.
- `Sanitize`: replaces Windows-invalid characters (`< > : " / \ | ? *`) and control characters with `_`, trims whitespace and trailing dots/spaces, prefixes reserved device names (`CON`, `PRN`, `AUX`, `NUL`, `COM1-9`, `LPT1-9`) with `_`, truncates to 150 chars (surrogate-safe).
- Blank template or empty result falls back to `Track NN`.
- File names never use source-file tag fallback (only cue-resolved values), so names are stable regardless of the audio file's tags.

### 4.3 Orchestration — `SplitService`

`SplitService(IEnumerable<IAudioSplitter>)` runs a whole split. Phases, in order (all pre-flight happens **before anything is written**):

1. **Parse** the cue (file must exist).
2. **Plan** tracks and filter to audio tracks; an all-data sheet returns an empty `SplitResult`.
3. **Resolve sources**: every referenced `FILE` name is resolved relative to the cue's directory and must exist.
4. **Select backends**: the first splitter whose `CanHandle` returns true per source file. The app registers `PcmAudioSplitter` first, then `FfmpegAudioSplitter` when ffmpeg is located, so managed PCM always wins for WAV/AIFF. No backend → `AudioSplitException` with a clear "needs ffmpeg" message.
5. **Probe** each distinct source exactly once (`ProbeAsync`), caching `AudioSourceInfo`.
6. **Validate ranges** against the real audio duration (negative start, start ≥ duration, end > duration all throw).
7. **Pre-flight outputs** without touching the disk: full-path output calculations; **protected inputs** (all source files + the cue sheet, case-insensitive) can never be outputs (`InvalidOperationException`); duplicate output paths are rejected; existing outputs abort the run unless `OverwriteExisting`.
8. **Write**: create the output directory, then write the audio tracks with **bounded parallelism** — `Parallel.ForEachAsync` at degree `Math.Clamp(MaxParallelTracks ?? AutoParallelism(), 1, 64)`, where `AutoParallelism() = clamp(ProcessorCount / 2, 1, 4)`. Each iteration reports `Splitting` progress, resolves metadata (`BuildMetadata`), splits, and reports a terminal `Done`/`Failed`; results land in distinct slots of an index-addressed array, so `SplitResult.Tracks` stays in cue order without locks. Per-track failures are recorded as `SplitTrackResult(Succeeded: false, Error)` and the run **continues**. Cancellation throws `OperationCanceledException` (the app's UI shows "Cancelled" for unwritten tracks). `MaxParallelTracks = 1` reproduces the old sequential run exactly.

**`SplitOptions`** — `OutputDirectory`, `Pregap` (default `AppendToPreviousTrack`), `NameTemplate` (null → default), `OverwriteExisting`, `VerifyIntegrity` (default `true`), `MaxParallelTracks` (null → auto heuristic; clamped to [1, 64]).

**`SplitProgress`** — a **per-track** event: `(TrackIndex, TotalTracks, Track, Phase, TrackFraction, Error?, Verified?)`. `Phase` is a `SplitTrackPhase` (`Splitting`, `Verifying`, terminal `Done`/`Failed`); `TrackFraction` is 0..1 within the current phase (final value on the terminal report); `Verified` is set on the terminal `Done` report. Per track the sequence is `Splitting(0)` → throttled `Splitting` fractions → `Verifying(0..1)` → exactly one terminal `Done`/`Failed`, and no events arrive after `SplitAsync` returns. The backend-facing `TrackProgress`/`TrackProgressStage` is unchanged — a per-track forwarder maps it onto `SplitTrackPhase` and throttles reports (emit on a phase change, a ≥ 0.02 fraction step, or ≥ 250 ms; terminal reports are never throttled). There is no overall fraction: consumers aggregate per-row state (the GUI) or count printed lines (the CLI).

**`SplitResult`** — one `SplitTrackResult(TrackNumber, Title, OutputPath, Succeeded, Error?, Verified?)` per audio track plus aggregates (`SucceededCount`, `FailedCount`, `Succeeded`, `Failures`). `Verified` is `true` when the track was verified sample-exact, `null` when verification was skipped/not applicable.

**Metadata resolution** (`BuildMetadata`) — cue values always win; missing fields fall back to source-file tags:

| Tag | Resolution order |
|---|---|
| Title | cue `TRACK TITLE` → source `title` (only when the source holds a single track) → `Track NN` |
| Artist | track `PERFORMER` → sheet `PERFORMER` → source `artist` → source `album_artist` |
| Album | sheet `TITLE` → source `album` |
| Album artist | sheet `PERFORMER` → source `album_artist` → source `artist` |
| Genre | `REM GENRE` → source `genre` |
| Date | `REM DATE` → source `date` |
| Track | cue track number, formatted `NN/TT` |

### 4.4 Audio backends

**Contract**

```csharp
public interface IAudioSplitter
{
    bool CanHandle(string filePath);   // content-based, must not throw for unrecognized files
    Task<AudioSourceInfo> ProbeAsync(string filePath, CancellationToken cancellationToken = default);
    Task<bool> SplitAsync(
        string sourcePath, string outputPath,
        TimeSpan start, TimeSpan? end,
        TrackMetadata metadata,
        bool verifyIntegrity = true,
        IProgress<TrackProgress>? progress = null,
        CancellationToken cancellationToken = default);
    // progress reports (Stage, Fraction): Splitting for the write, then Verifying when verification starts;
    // returns true = verified sample-exact, false = verification skipped/not applicable;
    // a mismatch (or a verification step that cannot run) throws AudioSplitException.
}
```

- `TrackProgressStage` — `Splitting` or `Verifying`; `TrackProgress(Stage, Fraction)` is the per-track progress payload with fraction within the stage.

- `AudioSourceInfo`: `FilePath`, `TotalSamples` (frames), `SampleRate`, `Channels`, `BitsPerSample` (0 when n/a), `Codec`, and canonical `Tags`.
- Backends must never modify the source. Writes are staged in a temporary `.cuechop-<guid>.tmp<ext>` file beside the destination and moved over the final path only after the write and optional verification succeed; failures clean up the staged file and leave any pre-existing output untouched.

**PCM backend** (`PcmAudioSplitter` + `Pcm/`)

- `CanHandle` = `PcmHeaderReader.TryRead` succeeds, i.e. uncompressed WAV (`PCM`, `IEEE_FLOAT`, extensible PCM/float) and AIFF/AIFC (`NONE`, `sowt`). **RF64 and compressed WAV/AIFF are deliberately rejected** so the ffmpeg backend handles them.
- Splits by copying the exact source bytes of `[startSample, endSample)` (sliced at `BlockAlign` boundaries) behind a freshly built canonical header — no decode/re-encode.
- Header writing (`PcmFileWriter`): WAV `fmt `/`data` (+ `LIST INFO` tags, odd-byte padding); AIFF `COMM`/`SSND` (80-bit extended sample rate) and AIFC `FVER`/`sowt`; enforces the RIFF/AIFF 4 GiB limits.
- Tag writing: WAV `LIST INFO` (`INAM`, `IART`, `IPRD`, `ICRD`, `IGNR`, `IPRT`); AIFF/AIFC `ID3 ` chunk (ID3v2.4, UTF-8). Tag reading: the same chunks plus AIFF `NAME`/`AUTH`/`ANNO` and ID3v2.2–2.4.
- Verification: re-read the written file with `PcmHeaderReader` and compare its PCM payload bytes with the source range via `PcmPayloadComparer` (64 KiB chunks, `ArrayPool` buffers); reports the `Verifying` stage before comparing.

**ffmpeg backend** (`FfmpegAudioSplitter`, `FfmpegLocator`, `FfmpegTools`, `Ffmpeg/`)

- Catch-all: `CanHandle` = "the file exists". Probe asks `ffprobe` for a JSON stream description (`codec_name`, `sample_rate`, `channels`, `bits_per_sample`/`bits_per_raw_sample`, `duration`, `format_tags`, `stream_tags`).
- Codec strategy:
  - **Re-encode to the same codec** (lossless, sample-accurate): `flac`, `alac`, `wavpack`, `tta`.
  - **APE** (`ape`): ffmpeg decodes the segment to a temp WAV at the source bit depth (`pcm_s16le`/`pcm_s24le`/`pcm_u8`), Monkey's Audio's user-installed `MAC.exe` re-encodes it (`MAC.exe <wav> <out.ape> -c<level>`, lossless; the level is parsed from ffprobe's APE stream extradata via `ApeExtradata` — the probe requests `extradata` with `-show_data`, levels 1000/2000/3000/4000/5000; missing/malformed extradata or an unknown level fails probing pre-flight with an explanatory error instead of guessing). If ffprobe reports an unknown/unsupported APE bit depth (not 8/16/24), probing fails pre-flight with an explanatory error and the split stops rather than risking 24→16-bit truncation. `MAC.exe` writes UTF-16LE stderr so the runner is called with `Encoding.Unicode`; `ApeTagWriter` appends an APEv2 tag (mac's `-t` splits values on `|`, so tags are written directly), and verification runs like other lossless codecs. `MacLocator.Locate()` searches the app directory, PATH (process + registry), and the default install dirs (`Program Files\Monkey's Audio x64`, `Program Files\Monkey's Audio`, `Program Files (x86)\Monkey's Audio`); missing `MAC.exe` fails at probe time with install instructions (https://www.monkeysaudio.com/). Monkey's Audio has no Linux build, so APE splitting is Windows-only.
  - **Stream copy** (`-c:a copy`): `mp3`, `mp2`, `mp1`, `aac`, `ac3`, `eac3`, `opus`, `vorbis`, WMA family, `dts`, `truehd`, `mlp`. Cuts snap to frame boundaries (±1 frame expected).
  - **Rejected at probe time (pre-flight)**: codecs ffmpeg can decode but has no muxer to write back into their own container — `tak`, `shorten`, `mp4als`, Musepack (`musepack7`/`musepack8`). Splitting them would require changing the audio format, which the app never does; the probe throws an `AudioSplitException` telling the user to convert to FLAC or WAV first.
  - Unknown codecs → `AudioSplitException` (also at probe time).
- Arguments: `-ss <start> -i <source> [-t <duration>] -map 0:a:0 -c:a <codec>`, metadata via `-metadata`, `-progress pipe:1` parsed per line (progress and `out_time*`). Always passes `-nostdin` (a closed stdin makes ffmpeg exit early).
- `FfmpegLocator.Locate()`: searches the app directory, then `PATH` (current process `PATH` merged with the **user and machine registry `PATH`** — Windows only — so a stale process environment still finds tools installed later). Requires *both* `ffmpeg` and `ffprobe` in the same directory; the file names are platform-dependent (`ffmpeg.exe`/`ffprobe.exe` on Windows, extension-less `ffmpeg`/`ffprobe` on Unix); `null` when missing.
- `IProcessRunner`/`SystemProcessRunner`: async child-process wrapper, both pipes drained concurrently, per-line stdout callback, whole-tree kill on cancellation with a 5 s drain. Redirected stdout/stderr are decoded as UTF-8 by default (ffmpeg/ffprobe emit UTF-8, not the Windows code page); a `RunAsync` overload accepts an `outputEncoding` (APE passes `Encoding.Unicode` for `MAC.exe`'s UTF-16LE output) and has a default-interface implementation that falls back to the original 4-argument method. `ProcessResult` captures stdout **as text** — never use it for binary data (verification decodes to temp WAV files instead).
- Verification (lossless re-encodes and APE only): reports the `Verifying` stage, decodes the written output **and** the source segment to canonical PCM WAV temp files (`-c:a pcm_s16le`/`pcm_s24le`/`pcm_u8` at the source bit depth, Guid-named in `Path.GetTempPath()`, deleted in `finally`), then compares payloads via `PcmHeaderReader` + `PcmPayloadComparer`. Stream-copy codecs return `false` without decoding or reporting `Verifying`. Decode errors or mismatches fail the track.

### 4.5 Tag canonicalization — `AudioTags`

Canonical keys: `title`, `artist`, `album`, `album_artist`, `genre`, `date`, `track`, `comment`. `NormalizeKey` strips whitespace/`_`/`-`, lowercases, and maps variants (`author`/`performer`→artist, `year`→date, `albumartist`→album_artist, `tracknumber`→track, `description`→comment). `AddIfMissing` deduplicates with "first wins". Text decoding is UTF-8 with Latin-1 fallback for legacy values.

---

## 5. App design (WinUI 3)

### 5.1 Window structure

`MainWindow` is a single window with a custom `TitleBar` (`ExtendsContentIntoTitleBar` + `SetTitleBar(AppTitleBar)`), a `MicaBackdrop`, and these areas:

1. **Header** — app icon (`AppIconImage`, `Assets/cuechop-icon.png`, square and sized to the title/description block height), `CueChop` title link (`AppLink`, opens `https://github.com/ValiantsinMaslionik/cuechop`), `Open .cue sheet` (accent button, multi-select picker).
2. **Error banner** — `ErrorBar` `InfoBar` for parse/pre-flight errors (1-based line number for parse failures).
3. **Empty state** / **Loaded state** (mutually exclusive grids).
4. **Loaded state**:
   - Album card: title, performer, track count, source file names.
   - **Options card**: output folder (read-only box + `Change…`), name template (`NameTemplateBox` + token hint + `ApplyTemplateButton`, sharing the output row's column layout), `OverwriteCheck` and `VerifyCheck` (left-aligned with the text boxes above), `BatchBar` (batch queue banner with `Clear queue`), progress bar, and the `OpenOutputButton`/`Cancel`/`Split` buttons. The app always splits with `PregapHandling.RemoveGaps`.
   - **Track list**: header row with `Number`, `File`, `Source`, `Status`, `Time` above a `ListView` whose row `DataTemplate` shows the matching cells (planned output file name from the current template). Column widths live in the shared `TrackListColumns` object; dragging a header resize grip updates the header and every row, and start times always show `mm:ss:ff` with leading zeros.
5. **Status bar** — `StatusText`.

**State machine (per sheet)**

| State | Trigger |
|---|---|
| Empty | no cue loaded |
| Loaded | successful `LoadSheet` |
| Splitting | `StartSplitAsync`/`StartBatchSplitAsync` (`SetBusy(true)` disables Open/Browse/template/checkboxes; shows Cancel) |
| Done / Partial / Failed / Cancelled | split result or exception |

Track statuses: `Queued`, `Starting…`, `Splitting…`, `Verifying…` (when the verify stage starts and "Verify sample-exact cuts" is checked), `Done ✓` (verified), `Done` (unverified/skipped), `Failed`, `Cancelled`, `Not written`, `Data track — skipped`.

### 5.2 Inputs & the batch queue

- Opening: file picker (multi-select), drag & drop (multiple `.cue` files, or the first dropped file), or command line (`cuechop-gui.exe a.cue b.cue …`). All flow through `OpenCueSheets(paths)`.
- `OpenCueSheets` loads the first sheet (`LoadSheet`), queues the rest in `_batchQueue`, and shows `BatchBar` ("N more cue sheets are queued — each splits into its own folder next to its cue", with `Clear queue`). A single-cue open clears the queue.
- `LoadSheet` parses, repopulates the track list, resets per-run UI (only when not busy), and applies the current name template.
- **Batch split** (`StartBatchSplitAsync`): iterates the queue, `LoadSheet`s each cue, splits into that cue's own directory with the shared template/overwrite/verify settings (pregap audio always removed), reports combined progress (`(sheetIndex + sheetFraction) / sheetCount`, where `sheetFraction` is aggregated from the rows' per-track state — finished rows count 1, active rows their fraction, queued rows 0) and per-sheet statuses, and summarizes failures. `Open folder` is only offered after single-sheet runs (a batch has many folders).

### 5.3 Name template

`ApplyNameTemplate` re-runs `SplitPlanner.CreatePlan` with the current sheet + pregap mode + template and refreshes each track row's planned output file name (`TrackItem.FileName`). It runs on sheet load, pregap changes, and when the user clicks `ApplyTemplateButton` (which surfaces plan errors in `ErrorBar`). The template box placeholder is `TrackFileNameBuilder.DefaultTemplate`.

### 5.4 Settings persistence

No settings are persisted today. Future persisted settings (e.g. the name template) should live in `%LOCALAPPDATA%\CueChop`, e.g. `settings.txt`.

### 5.5 Threading & async model

- All parsing/planning/splitting runs on the thread pool (`Task.Run(() => service.SplitAsync(...))`); the service writes tracks in parallel (§4.3), while a batch stays sheet-sequential.
- `Progress<SplitProgress>` is created on the UI thread, so its callbacks are marshalled back to the UI thread. Each per-track report updates its own `TrackItem` row (`Phase`/`Fraction`, keyed by plan index through `_audioRows` — data-track rows are excluded); the global bar sums the rows' fractions, with rows past the split (verifying, done, failed) counting 1 so the bar never rewinds when a track moves from splitting to verifying (backends report verification without a granular fraction).
- A single `CancellationTokenSource` (`_splitCts`) cancels the run; the Cancel button disables itself and cancels.
- `Open folder` uses `Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })`.

### 5.6 Packaging & entry-point constraints (must stay true)

- The track list is populated via `TracksList.Items.Add(...)`, not `ItemsSource = ObservableCollection<T>` (a plain implementation note; kept from the earlier Native AOT experiments).
- `MainWindow` must stay partial/XAML-generated (`x:Bind` in the `DataTemplate` and `INotifyPropertyChanged` status updates rely on it).
- The app defines `DISABLE_XAML_GENERATED_MAIN` and provides `Program.Main`, which must set `MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY = AppContext.BaseDirectory` **before** the Windows App SDK bootstrapper runs — the WASDK single-file targets require this for single-file publish.
- No reflection-based serialization/deserialization anywhere (keeps the code Native AOT-friendly and trimmer-friendly).

### 5.7 Icon

`Assets/cuechop.ico` (multi-size; source drawing `Assets/cuechop-icon.png`, also bundled as Content for the header image) is set as `<ApplicationIcon>` (exe icon) and at runtime via `AppWindow.SetIcon`. The runtime lookup tries, in order: `AppContext.BaseDirectory\Assets\cuechop.ico`, `AppContext.BaseDirectory\cuechop.ico`, exe-dir variants. This matters because single-file publish extracts bundled content (keeping its relative `Assets\` path) to `%TEMP%\.net\cuechop-gui\<hash>\` (the folder follows the assembly name), and `AppContext.BaseDirectory` points at the extraction root. Failure to load the icon is swallowed (cosmetic only).

---

## 6. Command-line tool design

`src/CueChop.Cli` is a thin, cross-platform (`net10.0`) console front end built on System.CommandLine. It contains no splitting logic: it parses arguments into `SplitOptions` and runs the same `SplitService` pipeline the app uses (PCM splitter first, ffmpeg backend when located). `CueChopCli.RunAsync(args, stdout, stderr, ct)` is the testable core — the tests drive it in-process; `Program.cs` only wires the streams, exit codes, and Ctrl+C.

### 6.1 Surface

```
cuechop [options] <album.cue> [more.cue ...]
```

| Option | Meaning |
|---|---|
| `-o, --output-dir <dir>` | write tracks to `<dir>` instead of the cue's own directory (single cue only) |
| `-t, --template <name>` | output file name template |
| `--overwrite` | replace existing output files instead of failing |
| `--no-verify` | skip sample-exact integrity verification |
| `--parallel <N>` | maximum number of tracks written at the same time (N ≥ 1; default an automatic value based on the processor count) |
| `--pregap <append\|prepend\|remove>` | pregap handling; default `remove` (matches the app UI) |
| `--list` | dry run: print the planned track table per sheet, write nothing |
| `-q, --quiet` | suppress per-track progress; errors and the summary still print |

Exit codes: `0` success · `1` a track or the run failed · `2` usage error or `CueParseException` (message carries the 1-based line) · `130` cancelled (Ctrl+C).

### 6.2 Behavior

- **Streams**: the run log, per-track progress, and the `--list` table go to **stdout**; errors and diagnostics go to **stderr** (`cuechop --list a.cue > tracks.txt` works).
- **Batch**: several cue sheets split in one run; each album writes into its own cue directory (mirrors the app's batch mode). `-o` is only valid with a single cue — using it with several cues is a usage error (exit 2).
- **`--list`** plans each sheet and prints the track table without writing anything.
- **Cancellation** (Ctrl+C) stops the current run and exits 130; unwritten tracks are simply not written.

### 6.3 Platform notes

- Compressed formats need ffmpeg on `PATH` (package-manager installs on Linux carry no `.exe` suffix; `FfmpegLocator` handles both). Plain WAV/AIFF albums work without it.
- APE is Windows-only: `MacLocator` finds no `MAC.exe` on Linux, so APE fails pre-flight with the install message. Users convert to FLAC/WAV or use the Windows build.

---

## 7. Key data-flow walkthroughs

### 7.1 Single split

1. `OpenCueSheet(path)` → `LoadSheet`: `CueParser.ParseFile` → track list UI → default output dir (cue's directory) → `ApplyNameTemplate`.
2. User edits options and clicks Apply → `ApplyNameTemplate` refreshes the track list file names.
3. `Split` → `StartSplitAsync`: build `SplitOptions` (output dir, `RemoveGaps`, template, overwrite, verify) → `BuildSplitters()` (PCM first, ffmpeg when located) → `Task.Run(service.SplitAsync(...))`.
4. `SplitService` runs the phases in §4.3, writing tracks in parallel; each per-track progress report updates its own row's status and progress bar, and the global bar sums the rows. Per-track results become `Done ✓`/`Done`/`Failed`.
5. On success with ≥1 written track: `OpenOutputButton` appears; the status bar appends "· cuts verified sample-exact" when any track was verified.

### 7.2 Verification (PCM / lossless re-encode)

Write track → backend reports `Verifying` (UI status column shows `Verifying…`) → (PCM) re-read payload & compare bytes against source range, or (ffmpeg lossless) decode output + source segment to temp WAVs and compare payloads → mismatch throws `AudioSplitException` → track is `Failed`, partial output deleted → UI shows `Failed`.

### 7.3 Batch

`OpenCueSheets([a, b, c])` → queue `[b, c]`, banner shown → `Split` → `StartBatchSplitAsync` iterates `[a, b, c]`: `LoadSheet` + split into each cue's directory, live per-sheet progress/statuses, combined failure summary → queue drained, banner hidden.

---

## 8. Error handling & data-safety model

- **Pre-flight (throws, nothing written):** missing cue/source, malformed cue (`CueParseException` with line number), no backend ("needs ffmpeg"), probe failures, ranges outside the audio, output = input, duplicate outputs, existing outputs (unless overwrite).
- **Per-track (recorded, run continues):** any exception during a single track's write or verification → `SplitTrackResult(Succeeded: false, Error)`. Cancellation is the only per-track exception that propagates.
- **Cleanup:** backends stage output in a sibling temp file and delete it on failure/cancellation (best-effort); the final output path is only replaced after success, so a failed overwrite keeps the previous file.
- **Protected inputs:** the source files and the cue sheet can never be output paths (case-insensitive full-path comparison in `SplitService`; the PCM/ffmpeg backends also refuse `output == source`).
- **UI degradation:** icon loading and Explorer launch failures are caught and surfaced non-fatally.

---

## 9. Build & packaging

### 9.1 Projects

- `CueChop.Core` — `net10.0`, `Nullable`, `ImplicitUsings`, `InternalsVisibleTo CueChop.Core.Tests`. No external packages.
- `CueChop` — `net10.0-windows10.0.19041.0`, `RuntimeIdentifier win-x64`, `UseWinUI`, `WindowsPackageType=None` (unpackaged), `WindowsAppSDKSelfContained=true` (dev builds stay framework-dependent for speed; the publish profile sets `SelfContained=true`), `EnableMsixTooling` (required for `resources.pri` embedding), `<ApplicationIcon>Assets\cuechop.ico</ApplicationIcon>`, `DISABLE_XAML_GENERATED_MAIN` (custom entry point), assembly name `cuechop-gui`, and a `BuildNumber` property that defaults to `$(Version)`. References `Microsoft.WindowsAppSDK.WinUI` + `.DWrite` **instead of the metapackage** (the metapackage drags in unused AI/ML/Search/Widgets native payload).
- `CueChop.Cli` — `net10.0`, `OutputType=Exe`, `AssemblyName=cuechop`, references `CueChop.Core` and `System.CommandLine` (exact version; no RID in the csproj — CI passes `-r` on the publish command line).
- `tests/CueChop.Core.Tests` — xUnit, references Core only.
- `tests/CueChop.Cli.Tests` — xUnit, references the CLI project; drives `CueChopCli.RunAsync` in-process.

### 9.2 Publish profiles & commands

| Target | Command | Output |
|---|---|---|
| Windows GUI | `dotnet publish src/CueChop/CueChop.csproj -p:PublishProfile=Standard-win-x64` | a **single self-contained `cuechop-gui.exe`** in `bin\publish\win-x64\` (~71 MB, compressed — bundles the .NET runtime and the Windows App SDK; no install needed). Settings: `PublishSingleFile`, `SelfContained=true`, `EnableCompressionInSingleFile=true`, `IncludeNativeLibrariesForSelfExtract` (the WASDK single-file targets enable `IncludeAllContentForSelfExtract` themselves and require it for WinUI SxS DLL redirection; `NoWarn=NETSDK1244` suppresses the legacy-mode warning until WASDK supports in-memory publishing; the bundled content and native DLLs self-extract to `%TEMP%\.net\cuechop-gui` at launch), `WindowsAppSDKSelfContained=true`, `EnableMsixTooling=true`, symbols off, referenced-project PDBs excluded. A `ZipPublishOutput` target (`AfterTargets="Publish"`, `Compress-Archive`) writes `bin\publish\CueChop-$(BuildNumber)-win-x64-gui.zip` containing only the exe. |
| Windows CLI | `dotnet publish src/CueChop.Cli/CueChop.Cli.csproj -c Release -r win-x64 -p:PublishSingleFile=true -p:SelfContained=true -p:EnableCompressionInSingleFile=true` | one self-contained `cuechop.exe` in `bin\Release\net10.0\win-x64\publish\` (no runtime install needed) |
| Linux CLI | same, with `-r linux-x64` | one self-contained `cuechop` in `bin\Release\net10.0\linux-x64\publish\` (no runtime install needed) |

### 9.3 Release packages

Every publish produces exactly three GitHub Release assets, versioned `YYMM.NN`:

| Package | Contains | Code signing |
|---|---|---|
| `CueChop-YYMM.NN-win-x64-gui.zip` | `cuechop-gui.exe` — the Windows desktop app | signed via SignPath (see below) |
| `CueChop-YYMM.NN-win-x64-cli.zip` | `cuechop.exe` — the Windows CLI | unsigned |
| `CueChop-YYMM.NN-linux-x64.zip` | `cuechop` — the Linux CLI | unsigned |

The Linux zip is built and zipped **on ubuntu-latest with the `zip` command** — `Compress-Archive` on Windows drops Unix permission bits, which would extract a non-executable binary.

### 9.4 Versioning & CI/CD

Build number format **`YYMM.NN`**: last two digits of the year, two-digit month, sequential build counter within the month (starts at 01). The manually triggered **Publish** workflow computes `NN` as the number of successful non-PR-check workflow runs created this month + 1 (merge builds and previous publishes; failed runs and PR checks never consume numbers) and publishes all three targets with `-p:Version=YY.MM.NN -p:InformationalVersion=YYMM.NN -p:BuildNumber=YYMM.NN`; `IncludeSourceRevisionInInformationalVersion=false` keeps `ProductVersion` exactly `YYMM.NN` (no `+commit` suffix). The `release` job downloads all three zips, computes their SHA-256, and creates the GitHub Release tagged `vYYMM.NN`. Local publishes default `BuildNumber=$(Version)` (1.0.0).

**Release signing** (Windows GUI only): on `main`, when the SignPath repository variables are configured (`SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG`, `SIGNPATH_SIGNING_POLICY_SLUG` plus secret `SIGNPATH_API_TOKEN`), the workflow uploads `cuechop-gui.exe` as a workflow artifact, signs it with SignPath (`default` artifact configuration in `.signpath/artifact-configurations/default.xml`, policy in `docs/CODE_SIGNING.md`), verifies the Authenticode signature with `Get-AuthenticodeSignature`, and repacks the zip around the signed exe. Without those variables the release is published unsigned. The CLI binaries are never signed. **Release notes** always include app changes, the three zips with their SHA-256, first-run SmartScreen/`Unblock-File` instructions (Windows), Linux setup notes (ffmpeg, `chmod +x`, the APE limitation), the code signing policy link, and whether the build was signed.

Other workflows: **`ci`** runs on push to `main` and dispatch — Release build + unit tests on Windows and on Linux (Linux builds only the cross-platform projects; the whole solution cannot build there because of the WinUI app); `[Trait("Category", "Integration")]` tests are excluded there. **`pr-check`** runs on every PR to `main`: Windows build + full test suite (with ffmpeg and Monkey's Audio installed) + UI smoke suite, plus a `pr-check-linux` job building the cross-platform projects and running the full suite (ffmpeg preinstalled; APE tests self-skip without `MAC.exe`).

### 9.5 Supported platforms / runtime

- Windows 10 1809+ / 11, x64 — GUI app and CLI. The published exes are fully self-contained: the .NET runtime and the Windows App SDK are bundled inside, so no runtime install is needed.
- Linux x64 — CLI only (no GUI). The published binary is self-contained; ffmpeg is external and required only for non-PCM sources; APE is unsupported (no Monkey's Audio build).

---

## 10. Testing strategy

- **Unit tests** (`tests/CueChop.Core.Tests`, 359 tests, 0 warnings): per-component classes — `CueParserTests` (encodings, quoting, multi-`FILE`, `INDEX 00/01`, duplicates/backwards/invalid times), `CueTimeTests`, `SplitPlannerTests` (all pregap modes, collisions, extensions), `TrackFileNameBuilderTests` (tokens, sanitization, reserved names, length cap), `SplitServiceTests` (fake splitter: happy path, metadata, progress, per-track failures, cancellation, pre-flight errors, verification flags, plus bounded parallelism — max in-flight degree, cue-order results under inverted delays, the per-track progress contract, failure/cancellation semantics, and report throttling), `PcmAudioSplitterTests` (WAV PCM/float/extensible, AIFF/AIFC, odd padding, tags, verification), `FfmpegAudioSplitterTests` (argument construction, progress parsing, codec strategy, error handling, verification logic), `FfmpegLocatorTests`.
- **CLI tests** (`tests/CueChop.Cli.Tests`): drive `CueChopCli.RunAsync` in-process — argument→`SplitOptions` mapping, defaults, `--list` output (and that it writes nothing), exit codes 0/1/2, `--parallel` mapping and `N < 1` usage errors, interleaved per-track phase lines, batch and overwrite semantics, plus an in-process PCM split end-to-end (no ffmpeg needed; runs on every OS, so the Linux CI jobs cover them).
- **Integration tests** (`FfmpegIntegrationTests`): real ffmpeg end-to-end through `SplitService` (FLAC sample-exact + verify, MP3 stream copy, mismatch detection). Every test returns immediately when `FfmpegLocator.Locate()` is `null`, so the suite stays green on machines without ffmpeg.
- **UI smoke suite** (`tests/UiSmoke/run-ui-smoke.ps1`): PowerShell UI Automation driving the real app (`System.Windows.Automation`, elements located by `AutomationId`). Scenarios: single cue (default output folder = cue dir, template + Apply, `Done ✓` statuses, Open folder), pregap removal with exact duration checks (RIFF-chunk parsing — app-written WAVs have a `LIST INFO` chunk before `data`), multi-`FILE` sheets, batch splitting (banner, per-cue outputs, completion status), FLAC verified (`Verifying…` status observed) vs MP3 unverified, APE verified when `MAC.exe` is installed (skipped otherwise), and a parallel split (42 tracks, all rows realized) where at least one row is observed active (`Starting…`/`Splitting…`/`Verifying…`) while another already shows `Done`/`Done ✓` (rows advance independently; a warm-up run caches the row status elements, then up to 10 split attempts tolerate the racy UIA sampling of a ~200 ms run). The script deletes its temp work dir.
  - Gotcha: the `.ps1` must stay **UTF-8 with BOM** — Windows PowerShell 5.1 otherwise misreads the non-ASCII `✓`/`—` characters.
- The smoke suite should be run against each publish target after packaging changes (Debug for fast iteration, then the published single exe).

---

## 11. Known limitations & deliberate tradeoffs

- **Frame formats** (MP3, AAC, Opus, …) are stream-copied: cuts land on frame boundaries, so tracks can be up to ~1 frame (≈ 26 ms) long/short. They are *not* integrity-verified (`Done` without `✓`).
- **WAV RIFF INFO cannot store album artist**; AIFF and ffmpeg-written formats can.
- **4 GiB limit** on RIFF/WAVE and AIFF outputs; RF64 is routed to ffmpeg.
- **APE is Windows-only**: Monkey's Audio has no Linux build, so the Linux CLI fails APE pre-flight with the install message. Users convert to FLAC/WAV or use the Windows build.
- **PREGAP/POSTGAP commands are parsed but not applied** (they describe silence absent from the source; only `INDEX 00` audio is split by pregap mode).
- **Batch output folders are fixed**: each queued sheet writes next to its own cue; a per-sheet override does not exist yet. The CLI's `-o` is likewise single-cue only.
- **Track numbers 1–99**, `INDEX` 0–99, times in whole CD frames (1/75 s).
- **Verification adds work**: PCM verification re-reads the output; lossless ffmpeg verification runs two extra decode passes. Users can uncheck "Verify sample-exact cuts" (CLI: `--no-verify`).

---

## 12. Extension points (how to change this safely)

- **New audio backend**: implement `IAudioSplitter`, add it to `BuildSplitters()` in `MainWindow` (and to `SplitServiceTests` fixtures). Keep `CanHandle` cheap and content-based; keep "source never modified" and partial-output cleanup.
- **New compressed codec**: add to `ReencodeCodecs` (lossless, sample-accurate) or `CopyCodecs` (frame-oriented) in `FfmpegAudioSplitter`; extend `SplitPlanner.MapFileType` if the cue `FILE` type should map to an extension.
- **New name-template token**: extend `TryExpandToken` in `TrackFileNameBuilder`; keep unknown tokens literal and sanitization last. Update the hint text in `MainWindow` and tests.
- **New persisted setting** (e.g. name template, output dir, overwrite): add a store in `%LOCALAPPDATA%\CueChop` following a robust-load/atomic-save pattern; add a checkbox/field in the options card, wire it into `SplitOptions` at `StartSplitAsync`/`StartBatchSplitAsync`.
- **Batch improvements**: per-sheet output override, a queued-sheets list, per-sheet failure retry. The queue model (`_batchQueue` + `UpdateBatchBanner` + `StartBatchSplitAsync`) is the place to extend.
- **Verification for frame formats**: compare durations/lengths within the known ±1-frame tolerance (currently skipped entirely).
- **New UI automation coverage**: add a scenario function to `tests/UiSmoke/run-ui-smoke.ps1`; new interactive controls must have stable `AutomationId`s (`x:Name` is enough for most WinUI controls).

## 13. Appendix — stable identifiers

**Automation IDs** (used by the smoke suite): `AppIconImage`, `AppLink`, `OpenButton`, `ErrorBar`, `AlbumTitleText`, `OutputFolderBox`, `BrowseButton`, `NameTemplateBox`, `ApplyTemplateButton`, `NameTemplateHint`, `OverwriteCheck`, `VerifyCheck`, `BatchBar`, `BatchText`, `BatchClearButton`, `OpenOutputButton`, `CancelButton`, `SplitButton`, `SplitProgressBar`, `TracksList`, `StatusText`, `AppTitleBar`.

**Canonical tag keys**: `title`, `artist`, `album`, `album_artist`, `genre`, `date`, `track`, `comment`.
