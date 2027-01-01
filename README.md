[README.md](https://github.com/user-attachments/files/37085466/README.md)
<div align="center">

<img src="assets/LazyCut.png" alt="LazyCut" width="96" />

# LazyCut

---

> Fast, local desktop video trimmer, cropper, and compressor built with `.NET 10`, `WebView2`, and bundled `FFmpeg` — featuring lossless stream-copy cuts, interactive aspect cropping, frame-accurate timeline scrubbing, and a distraction-free dark interface.

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![License](https://img.shields.io/badge/License-MIT-E0A800?style=flat-square)
![FFmpeg](https://img.shields.io/badge/FFmpeg-Bundled-28A745?style=flat-square&logo=ffmpeg&logoColor=white)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?style=flat-square&logo=windows&logoColor=white)
![Release](https://img.shields.io/badge/release-v1.0.0-10B981?style=flat-square)

---

</div>

## Downloading the App

> [!IMPORTANT]
> **Do not** clone this repository just to use the app. Use the installer download link below instead.

You can view all releases on the [releases page](https://github.com/hyxfv/LazyCut/releases).

| Platform | Download |
| :--- | :--- |
| **Windows (x64)** | [Download](https://github.com/hyxfv/LazyCut/releases/latest) |

You can browse the full source code [here](https://github.com/hyxfv/LazyCut).

> [!NOTE]
> Please report any bugs or feature requests on the [Issues](https://github.com/hyxfv/LazyCut/issues) page.

## Installation

### Windows

1. Download `LazyCut-Setup-1.0.0.exe` from the releases link above.
2. Run the installer and follow the setup wizard (no startup entries or background services are added).
3. Launch **LazyCut** from the Start Menu or Desktop shortcut.

> [!TIP]
> The release installer bundles `FFmpeg`, `FFprobe`, and the `.NET` runtime — no external tools or PATH setup required.

> [!WARNING]
> **Microsoft Edge WebView2 Runtime** is required on Windows (pre-installed on Windows 11 and most updated Windows 10 systems).

## Features

- **Instant Lossless Trimming** — Stream-copies video and audio (`-c copy`) when neither crop nor compression is enabled, exporting cuts in seconds with zero quality loss.
- **Interactive Video Cropping** — Drag corner handles or type exact even pixel dimensions (`W × H`) directly over the video stage.
- **One-Click Compression** — Optional `H.264` (`libx264`, CRF 26) + `AAC` re-encode mode to shrink file sizes for sharing.
- **Precision Timeline & Playback** — Frame-by-frame stepping, loop-selection preview, drag-and-drop file loading, and automatic proxy preview fallback for unsupported codecs.
- **Validation-First Exports** — Every output is verified via `ffprobe` before moving into place, leaving your original video untouched.

## Building from Source

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Inno Setup 6](https://jrsoftware.org/isdl.php) *(optional — auto-installed via `winget` when building the installer)*

### One-Click Release & Installer Build

Run `build-installer.bat` to automatically download `ffmpeg.exe` & `ffprobe.exe`, publish a self-contained `win-x64` binary, and compile `dist/LazyCut-Setup-1.0.0.exe`:

```bat
build-installer.bat
```

### Run in Development

```powershell
# 1. Fetch FFmpeg & FFprobe into ./bin/
powershell -ExecutionPolicy Bypass -File setup-ffmpeg.ps1

# 2. Launch the app
dotnet run --project LazyCut.csproj
```
