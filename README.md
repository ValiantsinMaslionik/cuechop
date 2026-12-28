# CueSplit — CUE Sheet Audio Splitter for Windows

**Split a single-file album (FLAC, WAV, AIFF, MP3, APE, …) into perfectly tagged individual tracks with a `.cue` sheet — free, open source, and lossless.**

Bought or downloaded an album that came as a single audio file with a little `.cue` sheet beside it?
cuesplit is a free, open-source cue sheet splitter for Windows 10 and 11. It reads the sheet and splits the album into separate, neatly named and tagged track files — cleanly, quickly, and without touching the original file.

- **No quality loss.** Every track keeps its original format and stays bit-identical to the source audio. PCM and lossless cuts (WAV, AIFF, FLAC, ALAC, WavPack, TTA, APE) are verified sample-perfect after writing.
- **Ready for your music player.** Tracks are named neatly and tagged with title, artist, album, genre, date, and track number, taken from the cue sheet (and the audio file's own tags when the sheet is silent).
- **Works the way you like.** Gap audio between songs is dropped so each track starts at its `INDEX 01`. You can also rename tracks with your own pattern, handle multi-disc albums, and split several albums in one go.
- **Simple and private.** A small desktop app for Windows: drop a cue sheet on the window, press Split, done. No accounts, no internet connection, no bundled dependencies.

## Download

Every published build is available as a GitHub Release tagged `vYYMM.NN`. Open the [Releases page](https://github.com/ValiantsinMaslionik/cuesplit/releases/latest), choose the latest release, and download the `CueSplit-YYMM.NN-win-x64.zip` asset. The archive contains a single self-contained `CueSplit.exe` — extract it anywhere and run it; no installer or .NET runtime is needed. Each release page lists the zip's SHA-256 checksum.

Windows SmartScreen may warn that the app is unrecognized until download reputation builds. Verify the SHA-256 checksum, then either right-click `CueSplit.exe` → **Properties** → check **Unblock** → **OK**, or run `Unblock-File .\CueSplit.exe` in PowerShell.

You can also download the latest release from the command line with the [GitHub CLI](https://cli.github.com):

```powershell
gh release download --repo ValiantsinMaslionik/cuesplit --pattern "CueSplit-*-win-x64.zip"
```

## Requirements

- Windows 10 1809+ or Windows 11, x64. The app is self-contained — no runtimes to install.
- Compressed formats (FLAC, MP3, AAC, Opus, …) need [ffmpeg](https://ffmpeg.org) installed on your machine; the app finds it automatically. Plain WAV/AIFF albums work without it.
- APE (Monkey's Audio) albums also need [Monkey's Audio](https://www.monkeysaudio.com/) installed (free, open source, provides `MAC.exe`), because ffmpeg can decode APE but cannot write it — see [Splitting APE albums](#splitting-ape-monkeys-audio-albums).

Split FLAC, WAV, AIFF, MP3, AAC, Opus, ALAC, WavPack, TTA, and APE albums on Windows — free and open source (GPLv3).

## Splitting APE (Monkey's Audio) albums

APE is supported, but ffmpeg can only decode APE — it cannot write `.ape` files. CueSplit therefore uses the free, open-source [Monkey's Audio](https://www.monkeysaudio.com/) command-line encoder `MAC.exe` to write the split tracks back in APE format, so every output track stays a real `.ape` file.

1. Install [Monkey's Audio](https://www.monkeysaudio.com/download.html).
2. Make sure [ffmpeg](https://ffmpeg.org) is installed as well — CueSplit uses it to probe and decode the source APE.
3. Open the album's `.cue` sheet and press **Split** as usual; the tracks are written as `.ape` files.

CueSplit finds `MAC.exe` automatically in the default Monkey's Audio install folder, beside `CueSplit.exe`, or on `PATH`. If `MAC.exe` is missing, the split stops before writing anything and shows an error with the download link.

Notes:

- Each track is decoded from the APE source with ffmpeg and losslessly re-encoded to APE with Monkey's Audio using the same compression level as the source file; the audio samples are identical to the source.
- Every APE track is verified sample-exact after writing (decode output and source segment, compare PCM), and temporary WAV files are deleted afterwards. Expect longer splits and extra temporary disk space compared with stream-copied formats.
- Tracks are tagged with `Title`, `Artist`, `Album`, `Album Artist`, `Year`, `Genre`, and `Track` (APEv2 tags), with the same cue-first, source-tags-fallback rules as other formats.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- **Committers and reviewers:** [Valiantsin Maslionik](https://github.com/ValiantsinMaslionik)
- **Approvers:** [Valiantsin Maslionik](https://github.com/ValiantsinMaslionik)

Release builds of `CueSplit.exe` are built from this repository by the `Publish` GitHub Actions workflow on GitHub-hosted runners and signed through SignPath; each signing request is approved manually by the maintainer. The private key is held in SignPath's HSM. See [docs/CODE_SIGNING.md](docs/CODE_SIGNING.md) for the build process and setup details.

**Privacy policy:** This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

## License

cuesplit is free and open-source software licensed under the [GNU General Public License v3.0](LICENSE) (GPLv3). You are free to use, study, share, and modify it; derivative works must be distributed under the same license.
