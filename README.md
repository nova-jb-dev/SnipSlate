<p align="left">
  <img src="src/SnipSlate/Assets/SnipSlate.png" alt="SnipSlate Icon" width="64" align="absmiddle" />
</p>

# SnipSlate

A fast, open-source Windows screen capture, scrolling capture, persistent annotation editor, and MP4 video recorder — built with .NET 10 WPF and packaged as both a Windows Installer (`SnipSlate-Setup.exe`) and a portable standalone `.exe`.

## Download

[![Download SnipSlate Installer](https://img.shields.io/badge/Download_Installer-SnipSlate--Setup.exe-2563EB?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/nova-jb-dev/Snipslate/releases/latest/download/SnipSlate-Setup.exe)
[![Download Portable EXE](https://img.shields.io/badge/Download_Portable-SnipSlate.exe-1E293B?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/nova-jb-dev/Snipslate/releases/latest/download/SnipSlate.exe)

- **Windows Installer (`SnipSlate-Setup.exe`)** *(Recommended)* — installs per-user (no admin required), adds Start Menu shortcut, registers in **Apps → Installed apps**, and enables Windows Startup.
- **Portable Single `.exe` (`SnipSlate.exe`)** — run directly with no installation.

---

## Features

### Capture Overlay, Scrolling & Video Recording
- **Unified Always-Dark Overlay (`Ctrl+Q` for photo, `Ctrl+Shift+Q` for video, both customizable):** Hides SnipSlate windows and dims every monitor behind a crisp 1 px high-contrast selection frame with accent corners and live pixel size readout.
- **Right-Click Window Snapping & All-Screens Key:** Right-click any visible window to select it cleanly (using DWM extended frame bounds), or press your configured key (default `Q`) to select every screen.
- **One Bar for Everything:** After selecting an area, choose **Capture**, **Scroll the page**, **Record video**, or **Cancel** (or drag again to select a different area). Pressing `Enter` confirms Capture when started from the photo shortcut, or Record video when started from the video shortcut.
- **Instant Photo Mode:** Turn off **Ask what to do after I select an area** in Settings to capture immediately as soon as you release the mouse or right-click a window.
- **Scrolling Capture with Live Preview:** Automatically scrolls a long page or document, detects vertical overlap, shows a live height counter (`Scrolling, 1,240 px so far`) plus a growing preview beside the selection (excluded from capture and omitted if there's no room), and lets you press **Stop and join** (`Esc`) or **Discard**.
- **Direct-Start MP4 Recording:** Choosing **Record video** starts recording immediately with the overlay cleared from the first frame. A red corner frame sits outside the recorded region and an always-dark bar offers **Pause / Resume**, **Start again**, **Discard**, and **Stop and save** (saving an H.264 `.mp4` and opening it straight in the editor). Both frame and bar are excluded from capture (`WDA_EXCLUDEFROMCAPTURE`).

### Editor, Theme & Flexible Layout
- **Dark, Light & Match Windows Themes:** Follows Windows appearance or lets you pin Dark or Light mode, with matching title bars and custom vector icons.
- **4-Way Independent Layout:** Dock the **Tools** rail on the **Left** or **Top**, and **Recent captures** on the **Right** or **Bottom** in any combination — directly from the editor or Settings — without losing your open image, selection, zoom, crop, undo history, or half-typed text.
- **10 Annotation Tools with Single-Key Shortcuts:** `Select (V)`, `Crop (C)`, `Arrow (A)`, `Box (B)`, `Circle (O)`, `Line (L)`, `Pen (P)`, `Highlight (H)`, `Text (T)`, and `Hide (X)`.
- **Hide (Blur & Redact):**
  - **Blur** with adjustable strength (`1–10`) averages pixels in tiles with a seeded per-cell shift and multi-pass smoothing.
  - **Redact** paints solid opaque `#000000` with no source pixels read or recoverable. For passwords and numbers, use **Redact** so nothing underneath is left in the image you share.
- **Full Undo & Redo (`Ctrl+Z` / `Ctrl+Y`):** Reverses add, move, restyle, text edit, delete, clear, and crop across every tool.
- **Persistent Editable Annotations:** Annotations save automatically to the `.png` on disk while keeping editable vector metadata in `%LOCALAPPDATA%\SnipSlate\annotations`. The untouched original stays in `%LOCALAPPDATA%\SnipSlate\originals` on your own PC so marks can be edited later.
- **Zoom & Video Playback:** `Ctrl + Scroll Wheel` zooms smoothly (`10%–600%`) alongside `−`, `100%`, `+`, and `Fit` controls. Selecting an `.mp4` opens the built-in video player.

### In-Window Library & Settings
- **Day-Grouped Captures & In-Window Library:** Captures are grouped by day (`Today`, `Yesterday`, date headings) with async in-memory cached thumbnails and Windows Shell video thumbnails/durations. Open **Library** inside the main window to search by file name, day (`Tuesday`), or time (`10:38`), and filter by **All**, **Photos**, or **Videos**.
- **Non-Blocking Undo Delete:** Deleting a capture from the editor or Library removes it immediately and offers **Undo** for 6 seconds before moving the file to the Windows Recycle Bin and cleaning up its sidecar/original files (pending deletes also finish cleanly when closing to tray or exiting).
- **In-Window Instant-Save Settings:** Opens inside the main window with **Back to editor** and saves every change immediately. Includes live shortcut capture (supports `Ctrl`/`Alt` combos, function keys, and `Print Screen`, with inline conflict checks), saving folder & recent count, video quality (`Smaller file` CRF 28, `Balanced` CRF 23, `Sharper` CRF 18) and frame rate (`15` / `30` / `60`), FFmpeg status/download/browse, Layout & Appearance toggles, and **Start with Windows**.

---

## Settings Reference

Open **Settings** from the editor/library title bar or system tray menu. Changes save immediately to `%APPDATA%\SnipSlate\settings.json`:

| Group | Setting | Default | Description |
| :--- | :--- | :--- | :--- |
| **Shortcuts** | Take a photo | `Ctrl+Q` | Global hotkey to start Photo capture |
| | Record a video | `Ctrl+Shift+Q` | Global hotkey to start Video capture |
| | Capture every screen, while selecting | `Q` | Single key pressed inside the overlay to select every screen |
| | Ask what to do after I select an area | `On` | Shows the overlay action bar after selection; turn off to capture photos on mouse release |
| **Saving** | Save captures to | `Pictures\SnipSlate\screenshots` | Folder for saved PNGs and MP4s |
| | Captures shown beside the editor | `20` | Number of recent items (`5–100`) shown beside/below the editor |
| **Video** | Quality | `Balanced` (`CRF 23`) | `Smaller file` (CRF 28), `Balanced` (CRF 23), or `Sharper` (CRF 18) |
| | Frames a second | `30` | `15`, `30`, or `60` fps |
| | FFmpeg | Auto-detected | Shows ready status, **Get it** download when missing, and **Use a different copy** |
| **Layout** | Tools | `Left` | `Left` or `Top` |
| | Recent captures | `Right` | `Right` or `Bottom` |
| | Appearance | `Dark` | `Match Windows`, `Dark`, or `Light` |
| **Starting up** | Start with Windows | `On` (packaged `.exe`) | Runs `SnipSlate.exe --startup` quietly in the system tray |

---

## Keyboard Shortcuts

| Shortcut | Where | Action |
| :--- | :--- | :--- |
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

## Building on Windows

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows 10/11:

```powershell
# Run tests
dotnet test tests/SnipSlate.Tests/SnipSlate.Tests.csproj -c Release

# Run in debug
dotnet run --project src/SnipSlate/SnipSlate.csproj

# Publish a single standalone SnipSlate.exe
dotnet publish src/SnipSlate/SnipSlate.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish/win-x64
```

> **Note on FFmpeg:** If `src/SnipSlate/Assets/ffmpeg.exe` is present during publish (as done automatically in GitHub Actions), it is embedded inside the single `SnipSlate.exe`. Otherwise, SnipSlate checks `PATH`, WinGet/Program Files, or offers a one-click download into `%LOCALAPPDATA%\SnipSlate\bin\ffmpeg.exe`.

---

## Data & Logs Locations

- **Settings:** `%APPDATA%\SnipSlate\settings.json`
- **Editable Annotation Sidecars & Originals:** `%LOCALAPPDATA%\SnipSlate\annotations` and `%LOCALAPPDATA%\SnipSlate\originals`
- **Crash / Diagnostic Logs:** `%LOCALAPPDATA%\SnipSlate\logs\snipslate.log`
- **Auto-Downloaded FFmpeg:** `%LOCALAPPDATA%\SnipSlate\bin\ffmpeg.exe`

---

## License

[MIT](LICENSE)
