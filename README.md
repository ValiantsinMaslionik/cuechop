# cuesplit

**Turn one big album file into perfectly tagged, individual tracks.**

Bought or downloaded an album that came as a single audio file (FLAC, WAV, MP3, …) with a little `.cue` sheet beside it?
cuesplit reads that sheet and splits the audio into separate track files — cleanly, quickly, and without touching the original file.

- **No quality loss.** Every track is cut straight from the original audio — nothing is re-encoded or transcoded, so the sound is identical to the source. Lossless cuts are even verified sample-perfect after writing.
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
- Compressed formats (FLAC, MP3, AAC, Opus, …) need [ffmpeg](https://ffmpeg.org) installed on your machine; the app finds it automatically. Plain WAV/AIFF albums work without it.

## For developers

```powershell
dotnet build CueSplit.slnx     # build everything
dotnet test CueSplit.slnx      # unit + integration tests
dotnet run --project src/CueSplit
```

Architecture and design are documented in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md); there's also an end-to-end UI smoke suite at `tests/UiSmoke/run-ui-smoke.ps1`.

## License

cuesplit is free and open-source software licensed under the [GNU General Public License v3.0](LICENSE) (GPLv3). You are free to use, study, share, and modify it; derivative works must be distributed under the same license.
