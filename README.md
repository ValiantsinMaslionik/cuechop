# CueChop — CUE Sheet Audio Splitter for Windows and Linux

**Split a single-file album (FLAC, WAV, AIFF, MP3, APE, …) into perfectly tagged individual tracks with a `.cue` sheet — free, open source, and lossless.**

Bought or downloaded an album that came as a single audio file with a little `.cue` sheet beside it?
cuechop is a free, open-source cue sheet splitter for Windows 10 and 11 — plus a command-line tool for Windows and Linux. It reads the sheet and splits the album into separate, neatly named and tagged track files — cleanly, quickly, and without touching the original file.

- **No quality loss.** Every track keeps its original format and stays bit-identical to the source audio. PCM and lossless cuts (WAV, AIFF, FLAC, ALAC, WavPack, TTA, APE) are verified sample-perfect after writing.
- **Ready for your music player.** Tracks are named neatly and tagged with title, artist, album, genre, date, and track number, taken from the cue sheet (and the audio file's own tags when the sheet is silent).
- **Works the way you like.** Gap audio between songs is dropped so each track starts at its `INDEX 01`. You can also rename tracks with your own pattern, handle multi-disc albums, and split several albums in one go.
- **Simple and private.** A small desktop app for Windows: drop a cue sheet on the window, press Split, done. No accounts, no internet connection, no bundled dependencies.

## Download

Every published build is available as a GitHub Release tagged `vYYMM.NN`. Open the [Releases page](https://github.com/ValiantsinMaslionik/cuechop/releases/latest), choose the latest release, and download the asset you need:

| Asset | Contains |
|---|---|
| `CueChop-YYMM.NN-win-x64-gui.zip` | `cuechop-gui.exe` — the self-contained Windows desktop app |
| `CueChop-YYMM.NN-win-x64-cli.zip` | `cuechop.exe` — the self-contained Windows command-line tool |
| `CueChop-YYMM.NN-linux-x64.zip` | `cuechop` — the self-contained Linux command-line tool |

Each archive holds a single self-contained executable — extract it anywhere and run it; no installer or .NET runtime is needed. Each release page lists the SHA-256 checksum of every zip.

Windows SmartScreen may warn that the app is unrecognized until download reputation builds. Verify the SHA-256 checksum, then either right-click the exe (`cuechop-gui.exe` or `cuechop.exe`) → **Properties** → check **Unblock** → **OK**, or run `Unblock-File .\cuechop-gui.exe` in PowerShell.

You can also download the latest release from the command line with the [GitHub CLI](https://cli.github.com):

```powershell
gh release download --repo ValiantsinMaslionik/cuechop --pattern "CueChop-*"
```

## Requirements

- Windows 10 1809+ or Windows 11, x64 (the command-line tool also runs on Linux x64). The apps are self-contained — no runtimes to install.
- Compressed formats (FLAC, MP3, AAC, Opus, …) need [ffmpeg](https://ffmpeg.org) installed on your machine; the app finds it automatically (on Linux, `sudo apt install ffmpeg`). Plain WAV/AIFF albums work without it.
- APE (Monkey's Audio) albums also need [Monkey's Audio](https://www.monkeysaudio.com/) installed (free, open source, provides `MAC.exe`), because ffmpeg can decode APE but cannot write it — see [Splitting APE albums](#splitting-ape-monkeys-audio-albums). APE is Windows-only: Monkey's Audio has no Linux build.

Split FLAC, WAV, AIFF, MP3, AAC, Opus, ALAC, WavPack, TTA, and APE albums — free and open source (GPLv3).

## Command-line tool

The CLI (`cuechop.exe` on Windows, `cuechop` on Linux) does the same splitting without the window — handy for scripts, batch jobs, and Linux.

```
cuechop [options] <album.cue> [more.cue ...]
```

| Option | Meaning |
|---|---|
| `-o, --output-dir <dir>` | write tracks to `<dir>` instead of the cue's own directory (single cue only) |
| `-t, --template <name>` | output file name template, e.g. `"{track:00} - {title}"` |
| `--overwrite` | replace existing output files instead of failing |
| `--no-verify` | skip the sample-exact integrity verification |
| `--pregap <append\|prepend\|remove>` | pregap handling; default `remove` (matches the app) |
| `--list` | dry run: print the planned track table for each cue sheet and write nothing |
| `-q, --quiet` | suppress per-track progress; errors and the summary still print |
| `--help`, `--version` | built-in |

Exit codes: `0` success · `1` a track or the run failed · `2` usage error or a malformed cue sheet (the message carries the 1-based line number) · `130` cancelled (Ctrl+C).

Examples:

```
cuechop album.cue                  # split into the cue's own directory, gaps removed
cuechop --list album.cue           # preview the planned tracks, write nothing
cuechop -t "{track:00} - {title}" album.cue
cuechop a.cue b.cue c.cue          # batch: each album splits into its own directory
```

Pass several cue sheets to split them in one go; each album is written to its own directory, next to its cue (like the app's batch mode). `-o` is only valid with a single cue. `--list` writes only to stdout, so `cuechop --list album.cue > tracks.txt` works.

Compressed formats need ffmpeg: on Windows it must be on `PATH`, on Linux install it with `sudo apt install ffmpeg`. Plain WAV/AIFF albums work without it. APE albums are not supported on Linux (Monkey's Audio has no Linux build) — convert them to FLAC or WAV first, or split them with the Windows build.

## Splitting APE (Monkey's Audio) albums

APE is supported, but ffmpeg can only decode APE — it cannot write `.ape` files. CueChop therefore uses the free, open-source [Monkey's Audio](https://www.monkeysaudio.com/) command-line encoder `MAC.exe` to write the split tracks back in APE format, so every output track stays a real `.ape` file.

1. Install [Monkey's Audio](https://www.monkeysaudio.com/download.html).
2. Make sure [ffmpeg](https://ffmpeg.org) is installed as well — CueChop uses it to probe and decode the source APE.
3. Open the album's `.cue` sheet and press **Split** as usual; the tracks are written as `.ape` files.

CueChop finds `MAC.exe` automatically in the default Monkey's Audio install folder, beside `cuechop-gui.exe` (Windows GUI), beside `cuechop.exe` (Windows CLI), or on `PATH`. If `MAC.exe` is missing, the split stops before writing anything and shows an error with the download link. On Linux there is no Monkey's Audio build — convert APE albums to FLAC or WAV first, or split them with the Windows build.

Notes:

- Each track is decoded from the APE source with ffmpeg and losslessly re-encoded to APE with Monkey's Audio using the same compression level as the source file; the audio samples are identical to the source.
- Every APE track is verified sample-exact after writing (decode output and source segment, compare PCM), and temporary WAV files are deleted afterwards. Expect longer splits and extra temporary disk space compared with stream-copied formats.
- Tracks are tagged with `Title`, `Artist`, `Album`, `Album Artist`, `Year`, `Genre`, and `Track` (APEv2 tags), with the same cue-first, source-tags-fallback rules as other formats.

## Build from source

On Windows the whole solution builds and tests at once:

```powershell
dotnet build CueChop.slnx
dotnet test CueChop.slnx
```

On Linux only the cross-platform projects build (the WinUI app targets Windows):

```bash
dotnet build src/CueChop.Cli/CueChop.Cli.csproj
dotnet test tests/CueChop.Cli.Tests
```

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- **Committers and reviewers:** [Valiantsin Maslionik](https://github.com/ValiantsinMaslionik)
- **Approvers:** [Valiantsin Maslionik](https://github.com/ValiantsinMaslionik)

Release builds of the Windows GUI executable (`cuechop-gui.exe`) are built from this repository by the `Publish` GitHub Actions workflow on GitHub-hosted runners and signed through SignPath; each signing request is approved manually by the maintainer. The command-line binaries (`cuechop.exe`, `cuechop`) ship unsigned. The private key is held in SignPath's HSM. See [docs/CODE_SIGNING.md](docs/CODE_SIGNING.md) for the build process and setup details.

**Privacy policy:** This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

## License

cuechop is free and open-source software licensed under the [GNU General Public License v3.0](LICENSE) (GPLv3). You are free to use, study, share, and modify it; derivative works must be distributed under the same license.
