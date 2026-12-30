<p align="center">
  <img src="src/DropShelf.App/Assets/DropPad.png" width="96" height="96" alt="DropPad Icon" />
</p>

<h1 align="center">DropPad</h1>

<p align="center">
  A lightweight, local-first native Windows 11 floating file shelf, quick-action dock, screenshot snipper, OCR extractor, and local image/PDF/AI background-removal utility.
</p>

## Features

- **Floating Fluent Glass Shelf**: Non-activating, always-on-top panel (`WS_EX_NOACTIVATE` + Windows 11 Acrylic backdrop + rounded corners), Dark/Light/Auto themes, live backdrop opacity slider, edge-tab collapse with hover peek, edge-resize, and double-click maximize/restore.
- **Auto-Summon & Auto-Catch**: Automatically summons when dragging files in Explorer/Desktop (with optional mouse-shake trigger), plus optional **Auto-Catch** watchers for newly saved Windows Screenshots and Downloads.
- **Copy vs. Cut Modes**: Native OLE `DoDragDrop` with `Preferred DropEffect` so Explorer reliably copies or moves files even on the same NTFS volume.
- **Persistent Pinning**: Pin frequently dragged files, folders, or smart cards so they stay at the top, survive **Clear** and app restarts, and always drag out safely as **Copy**.
- **Screenshot Snip → Shelf (`Ctrl + Alt + S`)**: Multi-monitor, DPI-aware region snip overlay that drops lossless PNGs directly onto DropPad.
- **Built-in Windows 11 OCR**: One-click text extraction from any staged image using Windows 11's native `OcrEngine` (100% local, zero model downloads)—copies text to clipboard and adds a text card to DropPad.
- **Smart Content Cards & Memory-Only Clipboard**: Drop or paste colors (`#HEX` live swatches), links, and text snippets, plus optional RAM-only clipboard history that auto-clears on lock, sleep, or exit.
- **Click-or-Drag Quick Action Bar**: Zip, Copy Path, Desktop, Downloads, Windows Share Sheet, Media Tools, and undoable Recycle Bin (`FOF_ALLOWUNDO`).
- **Local Media Tools (`Convert` · `Compress` · `PDF` · `Remove BG`)**:
  - Image convert & resize with Windows WIC support (`.png`, `.jpg`, `.jfif`, `.webp`, `.avif`, `.heic`, `.ico`, `.bmp`, `.gif`, `.tiff`), EXIF auto-orient, default metadata privacy stripping, and 100 MP guardrail.
  - Verified lossless compression for PNG, JPEG, and PDF (with SHA-256-verified `oxipng.exe` and `qpdf.exe` via `tools/CompressionTools/fetch-tools.ps1`).
  - PDF merge, page extract/reorder (`3, 1, 5-8`), and Images-to-PDF.
  - Local GPU-accelerated AI background removal via **ONNX Runtime + DirectML** (with automatic CPU fallback) and explicit, SHA-256-verified on-demand downloads for **Fast (RMBG-1.4, ~42 MB)** and **Quality (BiRefNet FP16, ~467 MB)**.
- **Windows Integrations**: Optional **"Send to DropPad"** File Explorer context menu, `droppad` terminal CLI, `droppad://` URL scheme, and Launch at Windows Login.

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + Shift + Y` | Toggle DropPad shelf |
| `Ctrl + Alt + S` | Capture screenshot region to DropPad |
| `Space` | Quick Preview selected item (with Extract Text OCR for images) |
| `Ctrl + V` | Paste files, links, colors, or text onto DropPad |
| `Ctrl + ,` | Open Preferences |

## Build, Test & Install

Requires **.NET 10 SDK** on Windows 10/11:

```powershell
# Optional: fetch SHA-256-verified lossless compression tools (oxipng & qpdf)
.\tools\CompressionTools\fetch-tools.ps1

# Run unit tests (36 tests across Core & Media)
dotnet test DropShelf.sln

# Build portable ZIP & SHA256SUMS (plus Inno Setup installer if ISCC is installed)
.\build.ps1

# Or install directly per-user to %LOCALAPPDATA%\Programs\DropPad with Start Menu & Desktop shortcuts
dotnet publish src\DropShelf.App\DropShelf.App.csproj -c Release -o publish\DropPad
.\install-droppad.ps1
```
