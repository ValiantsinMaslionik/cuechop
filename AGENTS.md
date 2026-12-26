# cuesplit

CLI tool that splits single-file audio albums (FLAC, WAV, MP3, ...) into per-track files using a `.cue` sheet. Track titles, artists, numbering, pregaps, and offsets come from the cue sheet; audio is cut losslessly where the format allows it (FLAC, WAV) and re-encoded otherwise.

## Status

Early scaffold — no implementation stack has been chosen yet. Update this file with the real layout, build, and test commands once code lands.

## Conventions

- Keep cue-sheet parsing (metadata, track offsets, `INDEX 00`/`INDEX 01`, `REM` fields) separate from audio decoding/cutting and from CLI handling.
- Read cue files in their original encoding (UTF-8 with or without BOM, and legacy single-byte encodings such as CP1250/CP1251/Shift_JIS); do not assume ASCII.
- Never modify source audio or `.cue` files in place; write tracks to a separate output directory.
- Cover these in tests: multi-`FILE` cue sheets, relative and quoted filenames, pregap handling, and tracks missing `PERFORMER`/`TITLE`.
