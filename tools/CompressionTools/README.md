# Optional Lossless Compression Helpers

DropPad includes built-in pixel-verified PNG lossless compression and unsigned PDF stream repacking out of the box.

For maximum lossless savings across **PNG**, **JPEG**, and **PDF**, run `.\fetch-tools.ps1` (or place the official Windows x64 binaries in `Tools\CompressionTools\` alongside `DropPad.exe`):

- `oxipng.exe` (MIT — https://github.com/shssoichiro/oxipng)
- `qpdf.exe` (+ companion DLLs, Apache 2.0 — https://github.com/qpdf/qpdf)
- `jpegtran.exe` *(optional)* (IJG / libjpeg-turbo — https://github.com/libjpeg-turbo/libjpeg-turbo)

DropPad **fails closed**: an external helper is only executed when `manifest.json` exists in the same folder and its SHA-256 checksum matches:

```json
{
  "Sha256ByFileName": {
    "oxipng.exe": "<lowercase-sha256>",
    "qpdf.exe": "<lowercase-sha256>",
    "jpegtran.exe": "<lowercase-sha256>"
  }
}
```
