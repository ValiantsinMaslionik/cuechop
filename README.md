# cuesplit — CUE Sheet Audio Splitter for Windows

**Split a single-file album (FLAC, WAV, AIFF, MP3, APE, …) into perfectly tagged individual tracks with a `.cue` sheet — free, open source, and lossless.**

Bought or downloaded an album that came as a single audio file with a little `.cue` sheet beside it?
cuesplit is a free, open-source cue sheet splitter for Windows 10 and 11. It reads the sheet and splits the album into separate, neatly named and tagged track files — cleanly, quickly, and without touching the original file.

- **No quality loss.** Every track is cut straight from the original audio — nothing is re-encoded or transcoded, so the sound is identical to the source. Lossless cuts (WAV, AIFF, FLAC, ALAC, WavPack, TTA) are even verified sample-perfect after writing.
- **Ready for your music player.** Tracks are named neatly and tagged with title, artist, album, genre, date, and track number, taken from the cue sheet (and the audio file's own tags when the sheet is silent).
- **Works the way you like.** Gaps between songs can stay with the previous track, move to the next, or be dropped. You can also rename tracks with your own pattern, handle multi-disc albums, and split several albums in one go.
- **Simple and private.** A small desktop app for Windows: drop a cue sheet on the window, press Split, done. No accounts, no internet connection, no bundled dependencies.

## Download

Builds are published on demand via the **Publish** workflow on the [Actions page](https://github.com/ValiantsinMaslionik/cuesplit/actions/workflows/publish.yml).

1. Open the **Publish** workflow and press **Run workflow**.
2. When the run finishes, download the `CueSplit-YYMM.NN-win-x64` artifact.
3. Unzip it — inside is a single `CueSplit.exe`. Run it. Nothing to install.

Build numbers look like `2612.04`: year, month, and the build's sequence number that month.

## Requirements

- Windows 10 1809+ or Windows 11, x64. The app is self-contained — no runtimes to install.
- Compressed formats (FLAC, MP3, AAC, Opus, APE, …) need [ffmpeg](https://ffmpeg.org) installed on your machine; the app finds it automatically. Plain WAV/AIFF albums work without it.

Split FLAC, WAV, AIFF, MP3, AAC, Opus, ALAC, WavPack, TTA, and APE albums on Windows — free and open source (GPLv3).

## For developers

Built with C#, .NET 10, WinUI 3, and the Windows App SDK.

```powershell
dotnet build CueSplit.slnx     # build everything
dotnet test CueSplit.slnx      # unit + integration tests
dotnet run --project src/CueSplit
```

Architecture and design are documented in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md); there's also an end-to-end UI smoke suite at `tests/UiSmoke/run-ui-smoke.ps1`.

## License

cuesplit is free and open-source software licensed under the [GNU General Public License v3.0](LICENSE) (GPLv3). You are free to use, study, share, and modify it; derivative works must be distributed under the same license.
