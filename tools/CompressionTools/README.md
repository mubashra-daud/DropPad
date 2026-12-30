# Bundled Lossless Compression Helpers (Optional)

DropShelf includes built-in pixel-verified PNG lossless compression and unsigned PDF stream repacking out of the box.

For maximum lossless savings across **JPEG**, **PNG**, and **PDF**, place the official Windows x64 binaries in `Tools/CompressionTools/` alongside `DropShelf.exe`:

- `oxipng.exe` (MIT — https://github.com/shssoichiro/oxipng)
- `jpegtran.exe` (IJG / libjpeg-turbo — https://github.com/libjpeg-turbo/libjpeg-turbo)
- `qpdf.exe` (+ companion DLLs, Apache 2.0 — https://github.com/qpdf/qpdf)

If `manifest.json` is present in the same directory:
```json
{
  "Sha256ByFileName": {
    "oxipng.exe": "<lowercase-sha256>",
    "jpegtran.exe": "<lowercase-sha256>",
    "qpdf.exe": "<lowercase-sha256>"
  }
}
```
DropShelf verifies every helper's SHA-256 checksum before execution and refuses to run mismatched binaries.
