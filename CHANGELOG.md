# Changelog

All notable changes to **DropPad** are documented in this file.

## [1.0.0] - 2026-12-30

### Added
- **Floating Fluent Glass Shelf**: Non-activating (`WS_EX_NOACTIVATE`) always-on-top Windows 11 Acrylic window with Dark/Light/Auto themes, live backdrop opacity slider, edge-tab collapse with hover peek, edge-resize, and double-click maximize/restore.
- **Drag-and-Drop Core**: Permissionless Explorer drag auto-summon, optional shake-to-summon, native OLE `Copy` / `Cut` transfer modes, Stack / Unstack grouping, multi-select, native Shell thumbnails, Quick Preview (`Space`), and Recent Drops history drawer.
- **Persistent Pinning**: Pin frequently dragged files, folders, and smart cards across **Clear** and app restarts (with automatic durable staging for generated items and Copy-only drag protection).
- **Screenshot Snip → Shelf (`Ctrl + Alt + S`)**: Multi-monitor, DPI-aware region capture overlay that drops lossless PNGs directly onto DropPad.
- **Built-in Windows 11 OCR**: One-click local text extraction via `Windows.Media.Ocr.OcrEngine` from shelf cards or Quick Preview (copies to clipboard and creates a text card).
- **Auto-Catch Watchers**: Optional background watchers for newly saved Windows Screenshots and Downloads (with partial-download filtering and file-unlock waiting).
- **Smart Content Cards & Memory-Only Clipboard**: Live `#HEX` / `RGB` color swatches, web links, text snippets, and RAM-only clipboard history with sensitive-data filtering and lock/sleep auto-clear.
- **Quick Action Bar**: Click-or-drag Zip, Copy Path, Desktop, Downloads, Windows Share Sheet, Media Tools, and undoable Recycle Bin.
- **Local Media Tools (`Convert` · `Compress` · `PDF` · `Remove BG`)**:
  - Image convert & resize with Windows WIC decoding (`.png`, `.jpg`, `.jfif`, `.webp`, `.avif`, `.heic`, `.ico`, `.bmp`, `.gif`, `.tiff`), EXIF auto-orient, and default metadata stripping.
  - Pixel-verified lossless PNG/JPEG/PDF compression with fail-closed SHA-256 verification for optional `oxipng.exe`, `qpdf.exe`, and `jpegtran.exe`.
  - PDF merge, page extract/reorder (`3, 1, 5-8`), and Images-to-PDF.
  - GPU-accelerated local ONNX Runtime DirectML background removal with explicit SHA-256-verified downloads (`RMBG-1.4` Non-Commercial & `BiRefNet` MIT).
- **Windows Integrations & Installer**: Optional File Explorer `"Send to DropPad"` context menu, `droppad` CLI shim, `droppad://` URL scheme, Launch at Login, custom multi-size Windows `.ico`, `build.ps1`, `install-droppad.ps1`, and `installer/DropPad.iss`.
