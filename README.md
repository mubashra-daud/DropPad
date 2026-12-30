<p align="center">
  <img src="src/DropPad.App/Assets/DropPad.png" width="112" height="112" alt="DropPad Icon" />
</p>

<h1 align="center">DropPad</h1>

<p align="center">
  A native Windows 11 floating file shelf, quick-action dock, screenshot snipper, Windows OCR extractor, and local media toolkit.
</p>

<p align="center">
  Developed by <strong>Mubashra Daud</strong>
</p>

<p align="center">
  <a href="https://github.com/mubashra-daud/DropPad/releases/latest"><img src="https://img.shields.io/badge/Download-Windows%20(.exe)-3B82F6?style=for-the-badge&logo=windows" alt="Download DropPad.exe for Windows" /></a>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-3B82F6.svg" alt="MIT License" /></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4.svg" alt="Windows 10/11" />
  <img src="https://img.shields.io/badge/.NET-10%20WPF-512BD4.svg" alt=".NET 10 WPF" />
  <img src="https://img.shields.io/badge/Privacy-100%25%20Local-10B981.svg" alt="100% Local" />
</p>

## See it in action

<p align="center">
  <img src="docs/demo.gif" alt="DropPad 4K Demo - Drag files, Pin, Windows OCR, Zip, and Drag to any app" width="100%" />
</p>

## Download for Windows

Grab the latest prebuilt Windows x64 binary from the [GitHub Releases](https://github.com/mubashra-daud/DropPad/releases/latest) page (no .NET runtime install required):

- **[DropPad.exe](https://github.com/mubashra-daud/DropPad/releases/latest/download/DropPad.exe)** : Standalone single-file executable. Download and double-click to run immediately.
- **[DropPad-win-x64.zip](https://github.com/mubashra-daud/DropPad/releases/latest/download/DropPad-win-x64.zip)** : Full portable bundle with verified `oxipng.exe` and `qpdf.exe` lossless compression helpers included.
- **[SHA256SUMS.txt](https://github.com/mubashra-daud/DropPad/releases/latest/download/SHA256SUMS.txt)** : Checksums to verify your download.

## Highlights

- **Floating Fluent Glass Shelf**: Non-activating (`WS_EX_NOACTIVATE`), always-on-top Windows 11 Acrylic window with rounded corners, Dark/Light/Auto themes, live backdrop opacity slider, edge-tab collapse with hover peek, optional **Auto-Hide After Drop** toggle (tucks into a compact edge panel as soon as you drop, reopens on hover), edge-resize, and double-click maximize/restore.
- **Auto-Summon & Auto-Catch**: Automatically summons when dragging files in Explorer or Desktop (with optional mouse-shake trigger), plus optional **Auto-Catch** watchers for newly saved Windows Screenshots and Downloads.
- **Copy vs. Cut Transfer Modes**: Native OLE `DoDragDrop` with `Preferred DropEffect` so Explorer reliably copies or moves even on the same NTFS volume.
- **Persistent Pinning**: Pin frequently dragged files, folders, or smart cards so they stay at the top, survive **Clear** and app restarts, and always drag out safely as **Copy**.
- **Screenshot Snip to Shelf (`Ctrl + Alt + S`)**: Multi-monitor, DPI-aware region snip overlay that drops lossless PNGs directly onto DropPad.
- **Built-in Windows 11 OCR**: One-click text extraction from any staged image using Windows 11's native `OcrEngine` (zero downloads). Copies extracted text straight to your clipboard and adds a text card to DropPad.
- **Smart Content Cards & Memory-Only Clipboard**: Drop or paste live `#HEX` / `RGB` color swatches, web links, and text snippets, plus optional RAM-only clipboard history that honors password-manager exclusion markers and auto-clears on lock, sleep, or exit.
- **Click-or-Drag Quick Action Bar**: Zip, Copy Path, Desktop, Downloads, Windows Share Sheet, Media Tools, and undoable Recycle Bin (`FOF_ALLOWUNDO`).
- **Local Media Tools (`Convert`, `Compress`, `PDF`, `Remove BG`)**:
  - **Convert & Resize**: Supports PNG, JPEG, JFIF, WebP, BMP, GIF, TIFF, plus Windows WIC formats (AVIF, HEIC/HEIF, ICO), with EXIF auto-orient, default EXIF/GPS metadata stripping, and a 100 MP decompression guardrail.
  - **Verified Lossless Compression**: Optimizes PNG, JPEG, and PDF without altering originals and publishes outputs only when verified smaller and content-equivalent.
  - **PDF Tools**: Merge PDFs, extract/reorder pages (`3, 1, 5-8`), and convert Images to PDF.
  - **Local AI Background Removal**: DirectML GPU-accelerated ONNX inference (with CPU fallback) using explicit, SHA-256-verified on-demand downloads (**BiRefNet MIT** or **RMBG-1.4 Non-Commercial**).
- **Windows Integrations**: Optional **"Send to DropPad"** File Explorer context menu, `droppad` terminal CLI, `droppad://` URL scheme, and Launch at Windows Login.

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + Shift + Y` | Toggle DropPad shelf |
| `Ctrl + Alt + S` | Capture screenshot region straight to DropPad |
| `Space` | Quick Preview selected item (with **Extract Text** OCR for images) |
| `Ctrl + V` | Paste files, links, colors, or text onto DropPad |
| `Ctrl + ,` | Open Preferences |

## Build from Source

Requires **.NET 10 SDK** on Windows 10 or Windows 11:

```powershell
# Optional: fetch SHA-256-verified lossless compression helpers (oxipng & qpdf)
.\tools\CompressionTools\fetch-tools.ps1

# Run all unit tests (Core & Media)
dotnet test DropPad.sln

# Build release package (standalone DropPad.exe + portable ZIP + SHA256SUMS)
.\build.ps1

# Or install directly per-user to %LOCALAPPDATA%\Programs\DropPad with Start Menu & Desktop shortcuts
dotnet publish src\DropPad.App\DropPad.App.csproj -c Release -o publish\DropPad
.\install-droppad.ps1
```

## Security, Privacy & Licenses

- **License**: Released under the [MIT License](LICENSE).
- **Security & Privacy Policy**: See [SECURITY.md](SECURITY.md) for the local-first threat model, clipboard protections, SHA-256 verification policy, and vulnerability reporting.
- **Third-Party & Codec Notices**: See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for all NuGet dependency, external helper, AI model, and OS codec licenses.
- **Changelog**: See [CHANGELOG.md](CHANGELOG.md).
