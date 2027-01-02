# Parallel Split Architecture — Design Spec

> **Status:** proposal (design only — no code changes yet)
> **Scope:** `CueChop.Core` orchestration (`SplitService`, `SplitOptions`, `SplitProgress`), its consumers (WinUI app, CLI), and the progress contract they share.
> **Companion doc:** [`per-track-progress-ui.md`](./per-track-progress-ui.md) — the track-list UI side of this work.

## 1. Goal

Write the audio tracks of a cue sheet **in parallel** instead of one-after-another, with **bounded concurrency**, while every existing guarantee holds:

- Pre-flight problems (missing files, bad ranges, duplicate/protected outputs, no backend, probe failures) still throw **before anything is written**.
- A failing track is still recorded in `SplitResult` and the run **continues**.
- Cancellation still throws `OperationCanceledException` and in-flight work unwinds cleanly (child processes killed, staged temp files removed).
- Every output is still staged in a temp file and moved into place only after write + optional verification succeeds.
- `SplitResult.Tracks` stays in **cue order**, so summaries and the UI are deterministic.

The UI counterpart — each track row showing its own live progress — is specified in the companion document.

## 2. Current State

`SplitService.SplitAsync` (`src/CueChop.Core/SplitService.cs`) runs a sequential `for` loop over the planned tracks (lines 163–205): report progress → build metadata → `await splitter.SplitAsync(...)` → record the result. Progress flows through a single `IProgress<SplitProgress>` where `SplitProgress` describes **the one track currently being written** (`CompletedTracks` + `CurrentTrack` + `TrackFraction`), and `SplitProgress.OverallFraction` assumes that single-track model.

The backends, by contrast, are **already safe to run concurrently** — this was audited against the code:

| Component | State | Parallel-safe? |
|---|---|---|
| `IAudioSplitter` instances | `FfmpegAudioSplitter` holds only `readonly` fields (`_tools`, `_runner`, `_macPath`); `PcmAudioSplitter` has no instance state | ✅ one instance can serve many concurrent `SplitAsync` calls |
| `StagedOutput` | temp name is `.cuechop-<guid>.tmp<ext>` beside the destination; `File.Move(overwrite: true)` commits after verify; failures delete the staged file | ✅ no cross-track interference |
| ffmpeg verification temp WAVs | `cuechop-verify-<guid>.wav` in `%TEMP%` | ✅ unique per call |
| `SystemProcessRunner` | fresh `Process` per call, both pipes drained concurrently, process **tree killed** on cancellation | ✅ concurrent use and per-track cancellation work today |
| Source file reads | `PcmAudioSplitter` opens the source with `FileShare.Read`; ffmpeg/ffprobe/MAC each open their own read handles | ✅ many concurrent readers of one file are fine |
| `ArrayPool<byte>.Shared` | rented per call | ✅ thread-safe by design |
| `FfmpegLocator` / `MacLocator` | stateless; called once up front (`BuildSplitters` / `RunCoreAsync`) | ✅ |
| Output directory | `Directory.CreateDirectory` once, in pre-flight | ✅ idempotent |

**Conclusion: parallelism is purely an orchestration concern. `IAudioSplitter` keeps its single-track API; no backend changes are required.**

## 3. Design Overview

1. **Bounded parallelism** in `SplitService`: run the per-track writes through `Parallel.ForEachAsync` with `MaxDegreeOfParallelism`.
2. **New option** `SplitOptions.MaxParallelTracks` (`int?`, default `null` = auto).
3. **New progress contract**: `SplitProgress` becomes a *per-track* event (track index + phase + fraction + terminal state), replacing the "current track" model.
4. **Index-addressed result array** keeps `SplitResult` in cue order without locks.
5. **One run-level `CancellationToken`** flows into every track task; backends already honor it.
6. **Pre-flight stays sequential** (parse, probe once per distinct source, validate, output-path checks).
7. **Batch stays sheet-sequential**; parallelism applies *within* each sheet.

## 4. Detailed Design

### 4.1 Options

```csharp
public sealed record SplitOptions(
    string OutputDirectory,
    PregapHandling Pregap = PregapHandling.AppendToPreviousTrack,
    string? NameTemplate = null,
    bool OverwriteExisting = false,
    bool VerifyIntegrity = true,
    int? MaxParallelTracks = null);   // new — null = auto
```

- **Auto heuristic:** `Math.Clamp(Environment.ProcessorCount / 2, 1, 4)`.
  Rationale: ffmpeg encode/decode and MAC are effectively single-threaded per process, and verification adds a second pass of CPU + disk I/O per track; capping at 4 bounds peak memory (decoded verify WAVs) and disk thrash on spinning disks, and halving keeps headroom for the UI/OS. A 2-core machine gets 1 (today's behavior).
- `MaxParallelTracks = 1` reproduces the current sequential run exactly — the escape hatch and the test baseline.
- Values are clamped to `[1, 64]`; `0`/negative is a usage error at the CLI (exit 2), not in Core.
- The GUI does not expose the setting in this iteration (hidden option, auto only); a settings UI can come later alongside persisted settings.

### 4.2 Execution Model

Replace the sequential loop with:

```csharp
int degree = options.MaxParallelTracks ?? AutoParallelism();
var results = new SplitTrackResult?[tracks.Count];

await Parallel.ForEachAsync(
    Enumerable.Range(0, tracks.Count),
    new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = cancellationToken },
    async (index, ct) =>
    {
        PlannedTrack track = tracks[index];
        // ... same per-track work as today: metadata, progress forwarder,
        // splitter.SplitAsync(...), result recording ...
        results[index] = outcome;   // distinct slot — no lock needed
    });

return new SplitResult(results.Select(r => r!).ToArray());
```

Per-iteration rules (unchanged semantics, new home):

- `BuildMetadata` is already a pure static function — shared as-is.
- Progress is wrapped in a **per-track forwarder tagged with the track index** (see §4.3). The forwarder instance lives inside one iteration's async state machine, so its mutable throttle state is confined to that track's progress stream — no locking.
- `OperationCanceledException` **rethrows** (today's contract): `ForEachAsync` stops scheduling new iterations and propagates the first cancellation; the token is also passed to each backend, which kills child process trees and deletes staged temps (existing behavior). Tracks that already committed their output stay written — same as today, where cancel never rolls back finished tracks.
- Any other exception is caught and recorded as a failed `SplitTrackResult`; the run continues (today's contract).
- Queued-but-not-started tracks simply never run after cancellation; the caller sees `OperationCanceledException` as now.

**Why `Parallel.ForEachAsync` and not a hand-rolled `Channel` worker pool:** it provides bounded concurrency, async iteration, and cancellation for free, with no extra machinery. Revisit a channel-based pool only if per-track pause/resume, priorities, or retries are ever needed.

### 4.3 Progress Contract (Core)

`SplitProgress`'s current shape (`CompletedTracks`, `CurrentTrack`, `TrackFraction`, `OverallFraction`) describes a single active track and is meaningless under parallelism. Replace it with a per-track event:

```csharp
/// <summary>Lifecycle phase of one track within a split run.</summary>
public enum SplitTrackPhase
{
    Splitting,   // backend is writing the output
    Verifying,   // backend is verifying the written output
    Done,        // track finished successfully (terminal)
    Failed,      // track failed (terminal)
}

/// <summary>Progress of one track within a split run, reported per track.</summary>
public sealed record SplitProgress(
    int TrackIndex,          // 0-based position in the plan — the stable row key for the UI
    int TotalTracks,
    PlannedTrack Track,
    SplitTrackPhase Phase,
    double TrackFraction,    // 0..1 within the current phase; final value on Done/Failed
    string? Error = null);   // set when Phase == Failed
```

- `SplitProgress.OverallFraction` is **removed** — with parallel tracks there is no single "current track" to derive it from. Consumers aggregate instead: the UI sums per-row fractions (it owns all rows); the CLI counts its printed lines.
- `TrackProgressStage` (`Splitting`/`Verifying`) stays exactly as it is — it is the **backend-facing** vocabulary reported through `IProgress<TrackProgress>` and does not change. The service maps it onto `SplitTrackPhase` and appends the terminal `Done`/`Failed` report.
- Reporting sequence per track: `Splitting(0)` → backend fractions (`Splitting`) → `Verifying(0..1)` when the backend starts verifying → `Done(fraction 1)` or `Failed` with the error message.
- This is a breaking change to a first-party library with no external consumers; the GUI, CLI, and tests update in the same PR.

**Report throttling (recommended, cheap):** PCM progress fires once per copy-buffer chunk and ffmpeg once per `-progress` line; with several tracks in flight that is a steady stream into `Progress<T>`'s UI-thread marshal. Gate reports inside the per-track forwarder: emit only when the phase changed, or the fraction moved ≥ 0.02, or ≥ 250 ms elapsed since the last emit (phase changes and terminal reports always pass). Terminal reports are never throttled.

### 4.4 Pre-flight Stays Sequential

Parsing, source resolution, backend selection, probing (**once per distinct source file** — unchanged), range validation, and output-path validation all remain as they are, before any track task starts. They are cheap relative to writing audio, and sequential pre-flight keeps the *first* error message deterministic. Parallel probing (concurrent `ffprobe` calls) is an optional future micro-optimization and explicitly out of scope.

### 4.5 Resource Limits and Risks

- **CPU:** `MaxDegreeOfParallelism` caps concurrent ffmpeg/ffprobe/MAC processes.
- **Disk:** each verifying ffmpeg track decodes up to two track-range WAVs into `%TEMP%` (`cuechop-verify-<guid>.wav`); peak usage ≈ degree × 2 × (track size as PCM). Bounded by the degree cap; GUID names make concurrent use safe (already true).
- **Memory:** PCM copy buffers are rented per track from `ArrayPool<byte>.Shared` — trivial at degree ≤ 4.
- **Same source, many tracks:** N concurrent readers/decoders of one file is fine on NTFS; the degree cap still applies.
- **Thread-pool blocking note (pre-existing, not introduced here):** `PcmAudioSplitter.VerifyIntegrity` is a synchronous comparison inside an async method. Under parallelism this blocks pool threads during verification; the thread pool compensates, and degree ≤ 4 bounds it. A follow-up can make PCM verification fully async — out of scope.

### 4.6 CLI Changes (`src/CueChop.Cli`)

- **New option:** `--parallel <N>` (N ≥ 1; default = auto). `N < 1` is a usage error (exit 2), like other bad options. Maps onto `SplitOptions.MaxParallelTracks`.
- **`StageProgressReporter` rework:** the current reporter dedupes on `CompletedTracks`, which only makes sense sequentially. The new reporter prints one line whenever a track's phase changes — start, `verifying…`, `done`, `failed: <message>` — lines interleaving across tracks, each tagged with its index and title, e.g.:

  ```text
  [01/12] 01. Intro — splitting…
  [02/12] 02. Song — splitting…
  [01/12] 01. Intro — verifying…
  [01/12] 01. Intro — done ✓
  ```

  (`✓` only when the track verified sample-exact — the reporter needs the verified flag, which the terminal `Done` report can carry; alternatively keep `Done` plain and leave the ✓ to the final per-track results table, which already prints verification. **Recommendation:** keep live lines plain (`done`), since `PrintTrackResults` already prints the verified summary — no new field needed.)
- `--quiet` unchanged (no per-track lines). Exit codes unchanged: 0 / 1 / 2 / 130.
- Batch (several cues) stays sheet-sequential; each sheet's tracks now run in parallel inside it.

### 4.7 Batch (GUI and CLI)

Sheets remain sequential — the GUI re-populates its single track list per sheet, and a queue view is future work. Parallelism applies within each sheet. The GUI's batch bar math `(sheetIndex + sheetFraction) / sheetCount` keeps working once the sheet fraction is aggregated from per-row state (see companion doc).

### 4.8 Testing Strategy

All new tests go in `tests/CueChop.Core.Tests` / `tests/CueChop.Cli.Tests` with the existing xUnit style:

1. **Concurrency proof (deterministic):** a fake `IAudioSplitter` that gates each track on a `TaskCompletionSource` and records max simultaneous in-flight calls. With degree *d* and enough tracks, assert max in-flight == *d* and that wall time scales ~tracks/*d* × delay. Also assert degree 1 == strictly sequential.
2. **Result ordering:** fake with *inverted* delays (last track finishes first) → `SplitResult.Tracks` still in cue order.
3. **Progress contract:** every track emits `Splitting` → (optional `Verifying`) → exactly one terminal `Done`/`Failed`; `TrackIndex` matches the plan position; no events after the run returns.
4. **Failure semantics:** one track throws → the others complete; the failure is recorded; ordering preserved; run result reflects it.
5. **Cancellation:** cancel mid-run → `OperationCanceledException`; queued tracks never reached the splitter; in-flight fake observes the token.
6. **Throttle (if implemented):** fraction steps below the gate produce no events; phase changes always do.
7. **CLI:** `--parallel` maps onto options; `--parallel 0`/`-1` → exit 2; progress-line format tests updated for interleaving; existing end-to-end PCM split test must pass with default auto parallelism.
8. **Existing suites** (`SplitServiceTests`, `FfmpegIntegrationTests`, `CueChop.Cli.Tests`, `tests/UiSmoke`) must pass; UI smoke status-text expectations may need touch-ups if row status strings change (the companion doc keeps them stable to minimize this).

### 4.9 Migration and Rollout

- One PR touching Core + GUI + CLI + tests + `docs/ARCHITECTURE.md` (kept in sync per repo convention) and `AGENTS.md` if the CLI surface line changes.
- Default behavior change (parallel writes, interleaved CLI lines) is user-visible → mention in release notes.
- No persisted settings, no output-format, and no on-disk layout changes.

### 4.10 Out of Scope / Future

- Cross-sheet batch parallelism (needs a queued-sheets view or multiple track lists).
- Per-track retry, pause/resume, or priority scheduling.
- Per-backend degree tuning (PCM-only albums could tolerate higher degrees than ffmpeg).
- Exposing the parallelism setting in the GUI / persisting it in `%LOCALAPPDATA%\CueChop`.
- Making PCM verification fully async (§4.5).
