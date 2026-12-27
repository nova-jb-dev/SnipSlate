<p align="left">
  <img src="src/SnipSlate/Assets/SnipSlate.png" alt="SnipSlate Icon" width="64" align="absmiddle" />
</p>

# SnipSlate

[![Download SnipSlate Installer](https://img.shields.io/badge/Download-Windows%20installer-blue)](https://github.com/nova-jb-dev/Snipslate/releases/latest/download/SnipSlate-Setup.exe)
[![Download Portable EXE](https://img.shields.io/badge/Download-Portable%20EXE-1E293B)](https://github.com/nova-jb-dev/Snipslate/releases/latest/download/SnipSlate.exe)

**SnipSlate** (Brackley Dev) is a local-first Windows desktop application for screen capture, scrolling page capture, persistent vector markup, privacy redaction, and MP4 screen recording:

1. **Capture** — grab any region, right-click a window to snap cleanly to its frame, press one key for every screen, or scroll and stitch a tall page with a live growing preview
2. **Record** — start an H.264 MP4 recording straight from the overlay with Pause/Resume, Start again, Discard, and Stop and save (frame and bar excluded from capture)
3. **Mark up & redact** — annotate with arrows, boxes, circles, lines, pen, highlighter, inline text, seeded Blur, and solid black Redact, with full Undo/Redo and editable saves
4. **Browse & manage** — search captures by file name, day, or time in the built-in Library, with 6-second Undo delete to the Recycle Bin

Built with **.NET 10**, **WPF**, and **FFmpeg** (embedded in release builds, zero telemetry, zero cloud accounts).

---

## Screenshots

| Editor (Default Layout) | Editor (Tools Top & Captures Bottom) |
| --- | --- |
| ![Editor Default Layout](docs/screenshots/01-editor-default.png) | ![Editor Tools Top and Captures Bottom](docs/screenshots/02-editor-top-bottom.png) |

| Capture Overlay | Library |
| --- | --- |
| ![Capture Overlay](docs/screenshots/03-capture-overlay.png) | ![Library](docs/screenshots/04-library.png) |

| Settings |
| --- |
| ![Settings](docs/screenshots/05-settings.png) |

All screenshots live in [docs/screenshots/](docs/screenshots/).

---

## Privacy & What Touches the Network

SnipSlate is designed so **your screenshots, recordings, and annotations never leave your machine**:

- **No accounts, no cloud sync, no telemetry, no crash reporting, no auto-update checks.**
- **Local storage only:**
  - Saved photos and MP4 recordings: `Pictures\SnipSlate\screenshots` (configurable in Settings).
  - Settings: `%APPDATA%\SnipSlate\settings.json`.
  - Editable annotation sidecars & untouched originals: `%LOCALAPPDATA%\SnipSlate\annotations` and `%LOCALAPPDATA%\SnipSlate\originals` (originals stay on your own PC so marks can be re-edited later; use **Redact** for passwords and sensitive numbers so nothing underneath is left in the exported PNG you share).
  - Crash & diagnostic logs: `%LOCALAPPDATA%\SnipSlate\logs\snipslate.log`.
- **Exact optional network traffic SnipSlate can make:**
  - **Only if FFmpeg is missing and you click Get it / confirm download:** downloads a Windows FFmpeg build archive from `github.com/BtbN/FFmpeg-Builds` (with `gyan.dev` fallback) and extracts `ffmpeg.exe` into `%LOCALAPPDATA%\SnipSlate\bin\ffmpeg.exe`. Release installers and portable EXEs already embed `ffmpeg.exe`, so normal usage makes **zero network requests**.

---

## Features & Shortcuts

### Capture Overlay, Scrolling & Video
- **Unified always-dark overlay:** Drag to select, right-click any window to snap to it (using DWM extended frame bounds), or press `Q` (customizable) for every screen.
- **One bar for photo, scroll, and video:** Choose **Capture**, **Scroll the page**, **Record video**, or **Cancel** (or drag again to select a different area). Turn off **Ask what to do after I select an area** in Settings to capture photos as soon as you release the mouse.
- **Scrolling capture:** Shows live height (`Scrolling, 1,240 px so far`) and a growing preview beside the selection (excluded from capture and omitted when there is no room). Press **Stop and join** (`Esc`) or **Discard**.
- **Direct-start video recording:** Starts immediately with the overlay cleared from frame 1, surrounded by a red corner frame outside the recorded area and an always-dark bar (**Pause/Resume**, **Start again**, **Discard**, **Stop and save**). Both bar and frame use `WDA_EXCLUDEFROMCAPTURE`.

### Editor, Library & Settings
- **Themes & 4-way layout:** Match Windows, Dark, or Light appearance; independently dock **Tools** (Left or Top) and **Recent captures** (Right or Bottom) without losing your image, zoom, selection, crop, undo history, or half-typed text.
- **In-window Library:** Day-grouped captures with search matching file name, day (`Tuesday`), and time (`10:38`), **All / Photos / Videos** filters, copy, open folder, and non-blocking 6-second **Undo** delete to the Recycle Bin.
- **In-window Settings:** Saves straight away with live shortcut capture (supports `Ctrl`/`Alt` combos, function keys, and `Print Screen`, with inline conflict checks), saving folder & recent count, video quality (`CRF 28` / `23` / `18`) & FPS (`15` / `30` / `60`), FFmpeg status, Layout, Appearance, and Start with Windows.

### Keyboard Shortcuts

| Shortcut | Where | Action |
| --- | --- | --- |
| `Ctrl+Q` *(customizable)* | Global | Take a photo |
| `Ctrl+Shift+Q` *(customizable)* | Global | Record a video |
| `Q` *(customizable)* | Capture Overlay | Select every screen |
| `Enter` | Capture Overlay | Confirm default action (Capture or Record video) |
| `Esc` | Capture Overlay / Scrolling | Cancel overlay, or Stop and join while scrolling |
| `V` / `C` / `A` / `B` / `O` / `L` / `P` / `H` / `T` / `X` | Editor | Switch tool (Select, Crop, Arrow, Box, Circle, Line, Pen, Highlight, Text, Hide) |
| `Ctrl+C` | Editor | Copy annotated image or video to clipboard |
| `Ctrl+S` | Editor | Save current image & annotations |
| `Ctrl+Z` / `Ctrl+Y` | Editor | Undo / Redo |
| `Delete` | Editor | Delete selected mark |
| `Ctrl + Scroll Wheel` | Editor | Zoom in / out around cursor (`10%–600%`) |
| `Esc` / `Ctrl+Enter` | Inline Text Box | Finish editing text |

---

## Settings Reference

| Group | Setting | Default | Description |
| --- | --- | --- | --- |
| **Shortcuts** | Take a photo | `Ctrl+Q` | Global hotkey to start Photo capture |
| | Record a video | `Ctrl+Shift+Q` | Global hotkey to start Video capture |
| | Capture every screen, while selecting | `Q` | Single key pressed inside the overlay to select every screen |
| | Ask what to do after I select an area | `On` | Shows the overlay action bar after selection; turn off for instant photo capture |
| **Saving** | Save captures to | `Pictures\SnipSlate\screenshots` | Destination folder for saved PNGs and MP4s |
| | Captures shown beside the editor | `20` | Number of recent items (`5–100`) shown beside or below the editor |
| **Video** | Quality | `Balanced` (`CRF 23`) | `Smaller file` (CRF 28), `Balanced` (CRF 23), or `Sharper` (CRF 18) |
| | Frames a second | `30` | `15`, `30`, or `60` fps |
| | FFmpeg | Auto-detected | Ready status, **Get it** download if missing, and **Use a different copy** |
| **Layout** | Tools | `Left` | `Left` or `Top` |
| | Recent captures | `Right` | `Right` or `Bottom` |
| | Appearance | `Dark` | `Match Windows`, `Dark`, or `Light` |
| **Starting up** | Start with Windows | `On` (packaged `.exe`) | Runs `SnipSlate.exe --startup` quietly in the system tray |

---

## Building from Source (Clean Clone)

### Prerequisites

- **Windows 10 / 11** with [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Inno Setup 6** (optional, needed only to build `SnipSlate-Setup.exe`)

### 1. Run Tests

```powershell
dotnet test tests/SnipSlate.Tests/SnipSlate.Tests.csproj -c Release
```

### 2. Publish Portable Single `.exe` & Installer

```powershell
dotnet publish src/SnipSlate/SnipSlate.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o publish/win-x64

# Optional: build per-user Windows installer
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" "installer\SnipSlate.iss"
```

Outputs:
- `publish/win-x64/SnipSlate.exe`
- `publish/installer/SnipSlate-Setup.exe`

---

## Installing, Updating & Uninstalling on Windows

### Download
- **Installer (recommended):** Download [**SnipSlate-Setup.exe**](https://github.com/nova-jb-dev/Snipslate/releases/latest/download/SnipSlate-Setup.exe).
- **Portable:** Download [**SnipSlate.exe**](https://github.com/nova-jb-dev/Snipslate/releases/latest/download/SnipSlate.exe) and run it directly with no installation.

### Install
- **Unsigned app warning:** Release `.exe` and setup builds are not Authenticode-signed, so Microsoft Defender SmartScreen may show **"Windows protected your PC"**. Click *More info* → *Run anyway* only after verifying you downloaded it from this repository's [latest release page](https://github.com/nova-jb-dev/Snipslate/releases/latest) (or built it yourself).
- **Run `SnipSlate-Setup.exe`:**
  - Installs **per-user only** into `%LOCALAPPDATA%\Programs\SnipSlate` — **no admin prompt**.
  - Adds a Start Menu shortcut and optionally enables **Start with Windows** (waits in the system tray so global shortcuts stay active).

### Update
- Close SnipSlate from the system tray and run the newer `SnipSlate-Setup.exe` (or replace the portable `SnipSlate.exe`). Your saved captures, settings, and annotation sidecars are kept intact.

### Uninstall
- Open **Settings → Apps → Installed apps**, find **SnipSlate**, and choose **Uninstall**.
- Your saved screenshots, recordings, and settings remain intact in `Pictures\SnipSlate\screenshots` and `%APPDATA%\SnipSlate`.

---

## Licence

- **SnipSlate:** [MIT License](LICENSE) — `Copyright (c) 2026 Brackley Dev`
