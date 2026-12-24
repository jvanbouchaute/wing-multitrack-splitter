# Behringer WING / WING Rack Multitrack Session Splitter

[![Latest Release](https://img.shields.io/github/v/release/jvanbouchaute/wing-multitrack-splitter?label=Download%20Latest%20Installer)](https://github.com/jvanbouchaute/wing-multitrack-splitter/releases/latest)

Splits **Behringer WING / WING Rack (`WING-LIVE`)** and **X32/M32 (`X-Live`)** SD card multitrack recordings into **sample-synchronized mono WAV tracks** ready to drop straight into any DAW.

---

## Features

- **Right-Click in Windows File Explorer** — Right-click any WING session folder, choose where to export, and get a clean `<SessionName>` subfolder filled with individual track WAVs.
- **Automatic 4 GB File Stitching** — Long recordings that the SD card splits across `00000001.WAV`, `00000002.WAV`, ..., `0000000C.WAV` are seamlessly stitched into one continuous WAV file per track with zero dropped samples.
- **100% DAW Synchronized** — Every track starts at sample `0` with identical length and embeds Broadcast Wave (`bext`) timestamp metadata (`TimeReference = 0`). Automatically uses `RF64` if an individual mono track ever exceeds 4 GB.
- **Automatic WING `.snap` Track Naming** — Reads your Behringer WING / WING Edit `.snap` snapshot file to name tracks after your actual inputs and stereo `_L` / `_R` pairs (`01_KICK.wav`, `02_SNARE.wav`, `07_OH_L.wav`, `08_OH_R.wav`, ...).
- **Console Markers Included** — Live markers dropped on the WING during recording are embedded directly inside every WAV file (standard `cue ` markers) and exported to `markers.csv`.
- **Live Progress & Time Remaining** — Shows real-time progress, MB/s speed, and estimated time remaining (`ETA`) both in the window and on the Windows taskbar.

---

## Installation (Windows 10 / 11)

1. Download **[`WingMultitrackSplitter-Setup.exe`](https://github.com/jvanbouchaute/wing-multitrack-splitter/releases/latest/download/WingMultitrackSplitter-Setup.exe)** from the [Releases page](https://github.com/jvanbouchaute/wing-multitrack-splitter/releases/latest).
2. Double-click **`WingMultitrackSplitter-Setup.exe`** and click **Install** *(no Administrator permissions required)*.
   - Adds **Split WING Session to WAV Tracks...** and **Split WING Session (Skip Silent Channels)...** to the Windows Explorer right-click menu.
   - Adds the `wing-split` command to your User `PATH` and creates a Start Menu shortcut.

### Uninstalling
Open **Windows Settings → Apps → Installed apps**, find **Behringer WING Multitrack Splitter**, and click **Uninstall** (or re-run `WingMultitrackSplitter-Setup.exe` and click **Uninstall**).

---

## How to Use in Windows File Explorer

1. Open your SD card's `X_LIVE` folder (or a session folder copied to your PC, such as `5CDBA356`).
2. Right-click the session folder (or `SE_LOG.BIN` / `00000001.WAV` inside it):
   > **Windows 11 Tip:** Hold **`Shift` + Right-Click** to open the full context menu directly in one click (or normal Right-Click → **Show more options**).
3. Click one of the two options:
   - **Split WING Session to WAV Tracks...** *(exports all recorded channels, e.g. 1–32)*
   - **Split WING Session (Skip Silent Channels)...** *(skips unused/empty 0-level channels)*
4. Select your parent destination folder (for example, `D:\Recordings`).
   - A subfolder named after your WING session (e.g. `D:\Recordings\AB-260627-ZAFFELARE\`) is created automatically with all synchronized `.wav` stems inside, and opens in Explorer when finished.

---

## Automatic Track Naming with a WING `.snap` File

Because the WING-LIVE SD card does not store channel names inside its raw WAV files, you can save a **`.snap`** snapshot from **WING Edit** (or a USB drive on the console) to name all your tracks automatically:

- **Automatic (for Explorer Right-Click):** Drop your `.snap` file into `X_LIVE\` (applies to all sessions on that card), the SD card root, or inside a specific session folder before right-clicking.
- **Manual (via Command Line):** Pass `--snap "C:\Path\To\YourShow.snap"`.

Tracks keep their 2-digit channel number prefix (`01_KICK.wav`, `02_SNARE.wav`, ...) so dragging them into your DAW preserves exact console channel order `1`–`32`.

---

## Command-Line Usage

```text
wing-split <session_folder_or_file> [options]
wing-split info <session_folder_or_X_LIVE_dir>
```

### Options

| Option | Description |
|---|---|
| `-o, --output <dir>` | Destination folder for split WAV tracks |
| `--pick-output` | Open the Windows Folder Picker dialog (creates `<SessionName>` subfolder) |
| `-b, --bits <16\|24\|32>` | Output PCM bit depth (default: `24` — lossless WING 24-bit audio) |
| `--skip-silent` | Skip completely silent channels (default exports all channels) |
| `--silence-db <dBFS>` | Treat tracks peaking below `<dBFS>` (e.g. `-90`) as silent |
| `-s, --snap <file.snap>` | Specify a WING `.snap` file for track names (auto-detected by default) |
| `--no-snap` | Ignore `.snap` files and use default `Track01..Track32` names |
| `--no-markers` | Do not embed WAV cue markers or create `markers.csv` |
| `--link <sd2_folder>` | Link a second WING-LIVE SD card session (channels 33–64) |
| `--prefix <text>` | Prepend custom text prefix to track filenames |
| `--no-number-prefix` | Omit `01_`, `02_` numeric channel prefixes |
| `--overwrite` | Overwrite existing WAV files instead of suffixing `(2)` |
| `--open` | Open the output folder in Explorer when complete |
| `-v, --version` | Show installed version |
| `-h, --help` | Show help |

### Examples

```powershell
# List all sessions on an SD card (or preview resolved .snap track names for one session)
wing-split info "F:\X_LIVE"
wing-split info "F:\X_LIVE\5CDBA356" --snap "C:\Shows\MyBand.snap"

# Split a session directly to a DAW project folder
wing-split "F:\X_LIVE\5CDBA356" --snap "C:\Shows\MyBand.snap" -o "D:\DAW\FridayGig\Audio"

# Open the folder picker and skip empty channels
wing-split "F:\X_LIVE\5CDBA356" --pick-output --skip-silent
```
