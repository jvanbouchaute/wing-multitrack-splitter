# WING / WING Rack Multitrack Session Splitter (`wing-split`)

[![CI](https://github.com/jvanbouchaute/wing-multitrack-splitter/actions/workflows/ci.yml/badge.svg)](https://github.com/jvanbouchaute/wing-multitrack-splitter/actions/workflows/ci.yml)
[![Security](https://github.com/jvanbouchaute/wing-multitrack-splitter/actions/workflows/security.yml/badge.svg)](https://github.com/jvanbouchaute/wing-multitrack-splitter/actions/workflows/security.yml)
[![Latest Release](https://img.shields.io/github/v/release/jvanbouchaute/wing-multitrack-splitter?label=latest%20installer)](https://github.com/jvanbouchaute/wing-multitrack-splitter/releases/latest)

A fast, standalone 64-bit Windows CLI and File Explorer right-click tool that splits **Behringer WING / WING Rack (`WING-LIVE`)** and **X32/M32 (`X-Live`)** SD card multitrack sessions into **sample-synchronized mono WAV tracks** ready for any DAW.

---

## Key Features

- **Windows Explorer Right-Click Integration**:
  - **Split WING Session to WAV Tracks...** — exports all recorded channels (`1..32` / `1..16` / `1..8`), opens the Windows 11 folder picker to choose a parent destination folder, and automatically creates a subfolder named after the WING session (e.g. `AB-260627-ZAFFELARE\`) containing the split WAV files.
  - **Split WING Session (Skip Silent Channels)...** — automatically omits unused pure-silent channels while keeping console channel numbering intact.
  - Works when right-clicking a session folder (e.g. `5C7D85F1`), an `X_LIVE` folder, `SE_LOG.BIN`, `00000001.WAV`, or empty folder background space.
- **Sample-Accurate 4 GB Take Stitching & Live ETA**:
  - Seamlessly stitches sequential FAT32 split files (`00000001.WAV` .. `0000000C.WAV`, etc.) across `0x8000` `JUNK`-padded sector headers with zero dropped or shifted samples, displaying a smoothed live progress bar and ETA countdown.
- **DAW Synchronization & Broadcast Wave (`bext`)**:
  - Every exported WAV track starts at sample `0`, has the exact same sample frame count, embeds BWF `TimeReference = 0` plus the decoded WING recording date & time, and automatically promotes to EBU Tech 3306 `RF64` if an individual stem ever exceeds 4 GiB.
- **Automatic Behringer WING `.snap` Track Naming**:
  - Automatically detects a `.snap` snapshot file in the session folder, `X_LIVE` folder, or SD root (or via `--snap <file.snap>`), resolving names across direct `WLIVE REC` (`CRD`) source patches, stereo source `_L` / `_R` pairs (`mode: "ST"`), `clink`-aware Channel Strips, User Signals (`USR`), Virtual Soundcheck `ALT` patches, and Stereo Buses/Mains/Matrices.
- **Live Console Markers**:
  - Extracts live performance markers from `SE_LOG.BIN`, embeds them directly inside every WAV file as standard `cue ` + `LIST/adtl/labl` chunks, and exports a DAW-ready `markers.csv` file.

---

## End-User Installation (Windows 10 / 11)

### Option 1: Single-File GUI Installer (Recommended)
Download **[`WingMultitrackSplitter-Setup.exe`](https://github.com/jvanbouchaute/wing-multitrack-splitter/releases/latest/download/WingMultitrackSplitter-Setup.exe)** from the [Latest GitHub Release](https://github.com/jvanbouchaute/wing-multitrack-splitter/releases/latest) and double-click it:
- Installs to `%LOCALAPPDATA%\Programs\WingMultitrackSplitter` (no Administrator / UAC prompt required).
- Registers the Windows File Explorer right-click menu options (with custom app icon), User `PATH`, Start Menu shortcut, and **Windows Settings → Apps → Installed apps** uninstaller.
- Supports silent deployment via `WingMultitrackSplitter-Setup.exe --silent` (and silent removal via `uninstall.exe --silent`).

### Option 2: Portable CLI Registration
```powershell
.\wing-split.exe install
```
*(Or double-click `install-explorer-menu.cmd`)*

> **Windows 11 Tip:** Hold **`Shift` + Right-Click** on a folder/file in Windows 11 Explorer to open the full context menu directly in one click (or normal Right-Click → *Show more options*).

Uninstall portable mode at any time:
```powershell
.\wing-split.exe uninstall
```

---

## Command-Line Usage

```text
wing-split <session_folder_or_file> [options]
wing-split info <session_folder_or_X_LIVE_dir>
wing-split install
wing-split uninstall
wing-split --version
```

### Options

| Option | Description |
|---|---|
| `-o, --output <dir>` | Destination directory for split WAV tracks |
| `--pick-output` | Open the Windows Folder Picker dialog (creates `<SessionName>` subfolder) |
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
| `-v, --version` | Print version string |

---

## Building, CI & Version Management

The project version lives in one single source of truth: **`VERSION`** (stamped automatically into both `wing-split.exe` and `WingMultitrackSplitter-Setup.exe` at build time).

### Local Build & Test
```powershell
.\build.cmd
python .\tests\test_wing_split.py
```

### Cutting a New Release (2 Ways)

1. **One-Click in GitHub UI (Recommended):**
   - Go to **Actions → Release & Version Bump → Run workflow**.
   - Pick **`patch`**, **`minor`**, **`major`**, **`current`**, or **`custom`** (`X.Y.Z`) and click **Run workflow**.
   - GitHub Actions automatically updates `VERSION` on `main`, tags `vX.Y.Z`, compiles `wing-split.exe` and `WingMultitrackSplitter-Setup.exe` on `windows-latest`, runs the full test suite, and publishes the GitHub Release with `WingMultitrackSplitter-Setup.exe`, portable `.zip`, and `SHA256SUMS.txt`.

2. **From Local CLI:**
   ```powershell
   # Bump patch (e.g. 1.0.0 -> 1.0.1), build, run tests, commit, and tag vX.Y.Z:
   .\release.cmd patch -Commit -Tag -Push

   # Or set an explicit version:
   .\release.cmd 1.2.0 -Commit -Tag -Push
   ```
   Pushing any `v*.*.*` tag automatically triggers `.github/workflows/release.yml` to build, verify, and publish the release assets.

---

## CI Security & Build Provenance

Every push and pull request runs automated security verification:
- **GitHub CodeQL (`.github/workflows/security.yml`):** Static Application Security Testing (`security-extended` suite) across all C# sources in `src/` and `installer/`.
- **Secret & Workflow Auditing:** Full-history secret scanning with SHA-256-verified **Gitleaks** plus static GitHub Actions workflow auditing with **Zizmor**, with third-party actions pinned to immutable commit SHAs and maintained weekly via **Dependabot** (`.github/dependabot.yml`).
- **Malicious Input Hardening Tests (`tests/test_wing_split.py`):** Tests path-traversal payloads (`..\..\`), reserved Windows device names (`CON`, `AUX`), oversized filenames, JSON nesting bombs, and truncated/corrupted WAV & `SE_LOG.BIN` headers.
- **SLSA Build Provenance Attestations:** Every CI/Release installer binary is cryptographically attested by GitHub Actions. Verify any downloaded installer with:
  ```powershell
  gh attestation verify WingMultitrackSplitter-Setup.exe -R jvanbouchaute/wing-multitrack-splitter
  ```
