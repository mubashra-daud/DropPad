# Third-Party Notices & License Audit

DropPad itself is licensed under the **MIT License** (see [LICENSE](LICENSE)).
Below is the complete license and codec disclosure for third-party libraries, optional external compression binaries, optional AI models, and OS codecs used by DropPad.

---

## 1. NuGet Runtime Dependencies

| Package | Version | License | Notes |
| :--- | :--- | :--- | :--- |
| **SixLabors.ImageSharp** | `3.1.12` | **Six Labors Split License 1.0** | Free under Apache-2.0 terms for open-source projects, personal use, and commercial organizations with **< $1M USD annual gross revenue**. Organizations exceeding $1M USD using it in closed-source commercial software require a Six Labors Commercial License. See [Six Labors License](https://sixlabors.com/pricing/). |
| **PDFsharp** | `6.1.1` | **MIT License** | Local PDF merging, page extraction, and PDF generation. |
| **Microsoft.ML.OnnxRuntime.DirectML** | `1.20.1` | **MIT License** | Local DirectML GPU / CPU ONNX inference for background removal. |

### Test-Only Dependencies (not shipped in releases)
- `xUnit` (`Apache-2.0`), `Microsoft.NET.Test.Sdk` (`MIT`), `xunit.runner.visualstudio` (`Apache-2.0`).

---

## 2. Optional Lossless Compression Binaries (Fetched via `tools/CompressionTools/fetch-tools.ps1`)

Not committed to source control; fetched from official upstream releases and verified at runtime via `manifest.json` SHA-256 checksums.

| Binary | Upstream | License |
| :--- | :--- | :--- |
| `oxipng.exe` | [shssoichiro/oxipng](https://github.com/shssoichiro/oxipng) | **MIT License** |
| `qpdf.exe` (+ DLLs) | [qpdf/qpdf](https://github.com/qpdf/qpdf) | **Apache License 2.0** |
| `jpegtran.exe` *(optional)* | [libjpeg-turbo](https://github.com/libjpeg-turbo/libjpeg-turbo) / [mozjpeg](https://github.com/mozilla/mozjpeg) | **IJG / Modified BSD-3-Clause** |

---

## 3. Optional On-Demand AI Background Removal Models (Never Bundled)

Downloaded only when explicitly triggered by the user inside **Media Tools → Remove BG** and verified against pinned SHA-256 hashes.

| Model Tier | Upstream | Size | License | Important Notice |
| :--- | :--- | :--- | :--- | :--- |
| **Quality (BiRefNet FP16)** | [onnx-community/BiRefNet-ONNX](https://huggingface.co/onnx-community/BiRefNet-ONNX) | ~467 MB | **MIT License** | Commercial-friendly. |
| **Fast (RMBG-1.4 Quantized)** | [briaai/RMBG-1.4](https://huggingface.co/briaai/RMBG-1.4) | ~42 MB | **bria-rmbg-1.4 (Non-Commercial)** | **Personal / non-commercial use only.** Commercial use requires a separate license from BRIA AI; commercial users should choose the MIT-licensed **BiRefNet** tier. |

---

## 4. Image & OCR Codecs Audit

| Format / Capability | Engine | Patent / Distribution Notes |
| :--- | :--- | :--- |
| **PNG, JPEG, JFIF, WebP, BMP, GIF, TIFF, TGA, QOI, PBM** | SixLabors.ImageSharp (built-in) | Royalty-free / expired patents; works out of the box. |
| **ICO, JXR, WDP** | Windows Imaging Component (WIC) | Built into Windows 10/11; no third-party codecs bundled. |
| **AVIF** | Windows WIC (`AV1 Video Extension`) | Royalty-free AOM AV1 codec provided by Windows / Microsoft Store if installed. |
| **HEIC / HEIF** | Windows WIC (`HEIF Image Extensions`) | Delegated strictly to OS-installed Windows codecs; DropPad does **not** bundle HEVC/H.265 decoders. |
| **OCR Text Extraction** | `Windows.Media.Ocr.OcrEngine` | Built into Windows 10/11 using user-installed OS language packs. |
