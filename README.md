# CueSplit — CUE Sheet Audio Splitter for Windows

**Split a single-file album (FLAC, WAV, AIFF, MP3, APE, …) into perfectly tagged individual tracks with a `.cue` sheet — free, open source, and lossless.**

Bought or downloaded an album that came as a single audio file with a little `.cue` sheet beside it?
cuesplit is a free, open-source cue sheet splitter for Windows 10 and 11. It reads the sheet and splits the album into separate, neatly named and tagged track files — cleanly, quickly, and without touching the original file.

- **No quality loss.** Every track is cut straight from the original audio — nothing is re-encoded or transcoded, so the sound is identical to the source. Lossless cuts (WAV, AIFF, FLAC, ALAC, WavPack, TTA) are even verified sample-perfect after writing.
- **Ready for your music player.** Tracks are named neatly and tagged with title, artist, album, genre, date, and track number, taken from the cue sheet (and the audio file's own tags when the sheet is silent).
- **Works the way you like.** Gaps between songs can stay with the previous track, move to the next, or be dropped. You can also rename tracks with your own pattern, handle multi-disc albums, and split several albums in one go.
- **Simple and private.** A small desktop app for Windows: drop a cue sheet on the window, press Split, done. No accounts, no internet connection, no bundled dependencies.

## Download

Every published build is available as a GitHub Release tagged `vYYMM.NN`. Open the [Releases page](https://github.com/ValiantsinMaslionik/cuesplit/releases/latest), choose the latest release, and download the `CueSplit-YYMM.NN-win-x64.zip` asset. The archive contains a single self-contained `CueSplit.exe` — extract it anywhere and run it; no installer or .NET runtime is needed.

You can also download the latest release from the command line with the [GitHub CLI](https://cli.github.com):

```powershell
gh release download --repo ValiantsinMaslionik/cuesplit --pattern "CueSplit-*-win-x64.zip"
```

## Requirements

- Windows 10 1809+ or Windows 11, x64. The app is self-contained — no runtimes to install.
- Compressed formats (FLAC, MP3, AAC, Opus, APE, …) need [ffmpeg](https://ffmpeg.org) installed on your machine; the app finds it automatically. Plain WAV/AIFF albums work without it.

Split FLAC, WAV, AIFF, MP3, AAC, Opus, ALAC, WavPack, TTA, and APE albums on Windows — free and open source (GPLv3).

## License

cuesplit is free and open-source software licensed under the [GNU General Public License v3.0](LICENSE) (GPLv3). You are free to use, study, share, and modify it; derivative works must be distributed under the same license.
