# WING / WING Rack Multitrack Session Splitter (`wing-split`)

A fast, standalone 64-bit Windows CLI and File Explorer right-click tool that splits **Behringer WING / WING Rack (`WING-LIVE`)** and **X32/M32 (`X-Live`)** SD card multitrack sessions into **sample-synchronized mono WAV tracks** ready for any DAW.

---

## Key Features

- **Windows Explorer Right-Click Integration**:
  - **Split WING Session to WAV Tracks...** — exports all recorded channels (`1..32` / `1..16` / `1..8`), opens the Windows 11 folder picker to choose a parent destination folder, and automatically creates a subfolder named after the WING session (e.g. `AB-260627-ZAFFELARE\`) containing the split WAV files.
  - **Split WING Session (Skip Silent Channels)...** — automatically omits unused pure-silent channels while keeping console channel numbering intact.
  - Works when right-clicking a session folder (e.g. `5C7D85F1`), an `X_LIVE` folder, `SE_LOG.BIN`, `00000001.WAV`, or empty folder background space.
- **Sample-Accurate 4 GB Take Stitching**:
  - Seamlessly stitches sequential FAT32 split files (`00000001.WAV`, `00000002.WAV`, ...) across `0x8000` `JUNK`-padded sector headers with zero dropped or shifted samples.
- **DAW Synchronization & Broadcast Wave (`bext`)**:
  - Every exported WAV track starts at sample `0`, has the exact same sample frame count, embeds BWF `TimeReference = 0` plus the decoded WING recording date & time, and automatically promotes to EBU Tech 3306 `RF64` if an individual stem ever exceeds 4 GiB.
- **Automatic Behringer WING `.snap` Track Naming**:
  - Automatically detects a `.snap` snapshot file in the session folder, `X_LIVE` folder, or SD root (or via `--snap <file.snap>`), resolving names across direct `CRD` record patches, Source names, Channel Strip names, User Signals (`USR`), Virtual Soundcheck `ALT` patches, and Stereo Buses/Mains/Matrices.
- **Live Console Markers**:
  - Extracts live performance markers from `SE_LOG.BIN`, embeds them directly inside every WAV file as standard `cue ` + `LIST/adtl/labl` chunks, and exports a DAW-ready `markers.csv` file.

---

## End-User Installation (Windows 10 / 11)

### Option 1: Single-File GUI Installer (Recommended for End-Users)
Distribute and double-click **`dist\WingMultitrackSplitter-Setup.exe`**:
- Installs to `%LOCALAPPDATA%\Programs\WingMultitrackSplitter` (no Administrator / UAC prompt required).
- Registers the Windows File Explorer right-click menu options (with custom app icon), User `PATH`, Start Menu shortcut, and **Windows Settings → Apps → Installed apps** uninstaller.
- Supports silent deployment via `WingMultitrackSplitter-Setup.exe --silent` (and silent removal via `uninstall.exe --silent`).

### Option 2: Portable CLI Registration
```powershell
.\wing-split.exe install
```
*(Or double-click `install-explorer-menu.cmd`)*

> **Windows 11 Tip:** Hold **`Shift` + Right-Click** on a folder/file in Windows 11 Explorer to open the full context menu directly in one click (or normal Right-Click -> *Show more options*).

Uninstall portable mode at any time:

```powershell
.\wing-split.exe uninstall
```
*(Or double-click `uninstall-explorer-menu.cmd`)*

---

## Command-Line Usage

```text
wing-split <session_folder_or_file> [options]
wing-split info <session_folder_or_X_LIVE_dir>
wing-split install
wing-split uninstall
```

### Options

| Option | Description |
|---|---|
| `-o, --output <dir>` | Destination directory for split WAV tracks |
| `--pick-output` | Open the Windows Folder Picker dialog to choose destination |
| `-b, --bits <16\|24\|32>` | Output PCM bit depth (default: `24` — lossless WING 24-bit audio) |
| `--skip-silent` | Omit pure-silent channels (default exports all channels) |
| `--silence-db <dBFS>` | Treat tracks peaking below `<dBFS>` (e.g. `-90`) as silent |
| `-s, --snap <file.snap>` | Explicit WING `.snap` file for track naming (auto-detected by default) |
| `--no-snap` | Disable automatic `.snap` discovery |
| `--no-markers` | Disable embedded WAV `cue ` markers and `markers.csv` |
| `--link <sd2_folder>` | Link a second WING-LIVE SD card session (channels 33–64) |
| `--prefix <text>` | Prepend custom text prefix to track filenames |
| `--no-number-prefix` | Omit `01_`, `02_` numeric channel prefixes |
| `--overwrite` | Overwrite existing WAV files instead of suffixing `(2)` |
| `--open` | Open the output folder in Explorer when complete |

### Examples

```powershell
# Split a WING session directly to a DAW project's Audio folder
wing-split "E:\X_LIVE\5C7D85F1" -o "D:\DAW Projects\LiveShow\Audio"

# Pop up a folder picker and skip empty channels
wing-split "E:\X_LIVE\5C7D85F1" --pick-output --skip-silent

# Inspect all sessions on an SD card without exporting
wing-split info "E:\X_LIVE"

# Link SD1 (tracks 1-32) + SD2 (tracks 33-64) with an explicit WING snapshot
wing-split "E:\X_LIVE\5C7D85F1" --link "F:\X_LIVE\5C7D85F1" --snap "D:\Shows\Band.snap" -o "D:\DAW\64ch"
```

---

## Building from Source

Uses the built-in Windows 64-bit C# compiler (`csc.exe`), requiring zero external SDK downloads:

```powershell
.\build.cmd
```
