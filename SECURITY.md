# Security Policy

## Supported Versions

| Version | Supported |
| ------- | --------- |
| 1.0.x   | Yes       |

## Security & Privacy Architecture

DropPad is designed as a **100% local-first, zero-telemetry Windows 11 desktop utility**:

- **Zero Telemetry & Offline by Default**: DropPad makes no background network connections, does not collect analytics, and requires no accounts. The only outbound network request occurs when a user explicitly clicks **Download Model** in **Media Tools → Remove BG**, downloading pinned Hugging Face ONNX weights over HTTPS with streaming expected-size and SHA-256 verification before moving the file into place.
- **Memory-Only Clipboard History**: Optional clipboard history is stored exclusively in RAM, never persisted to disk, honors Windows password-manager exclusion markers (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory`, `Clipboard Viewer Ignore`), marks copied-back text as `CanUploadToCloudClipboard = 0`, and clears automatically on Windows lock, logoff, sleep/suspend, disable, or exit.
- **Fail-Closed External Tool Verification**: Optional lossless compression helpers (`oxipng.exe`, `qpdf.exe`, `jpegtran.exe`) are only executed when `Tools\CompressionTools\manifest.json` exists and the file's SHA-256 checksum matches the manifest entry. Arguments are passed via `ProcessStartInfo.ArgumentList` with `--` end-of-options guards and strict timeouts.
- **Path, Symlink & IPC Defenses**:
  - Staging cleanup (`StagingManager`) verifies canonical paths strictly stay inside `%LOCALAPPDATA%\DropPad\Staging\`, ensuring external user files are never deleted.
  - `FileRoutingService.ResolveUniqueTargetPath` strips directory segments and rejects destination escapes.
  - Directory ZIP archiving and recursive folder copies skip NTFS reparse points/symlinks (`FileAttributes.ReparsePoint`) to prevent traversal loops.
  - Single-instance IPC uses a per-user named pipe (`PipeOptions.CurrentUserOnly`) with a 256 KB message cap.
  - Web link launches strictly enforce `http://` or `https://` schemes at the execution sink.
  - Image decoding enforces a `100,000,000` pixel (~400 MB RGBA) decompression-bomb guardrail and strips EXIF/GPS/XMP/IPTC metadata by default on image conversions and background cutouts (while preserving ICC color profiles).
  - Signed, encrypted, or XFA PDFs are detected via streaming O(1)-memory inspection and skipped untouched during lossless compression.

## Known Dependency Advisory Notes

- **`SixLabors.ImageSharp` `3.1.12`**: NuGet audit reports advisories (`NU1902`/`NU1903`, including `GHSA-gwg2-r3hj-4w44` malformed ICC CLUT allocation and `GHSA-j3p4-wp97-rph4` 32-bit floating-point TIFF `HistogramEqualization`).
  - DropPad **never calls `HistogramEqualization`**, enforces a 100 MP pixel cap before decoding, and processes user-selected local files only.
  - `SixLabors.ImageSharp` `3.2+` / `4.x` introduces build-time commercial license key enforcement under the Six Labors Split License; DropPad intentionally pins `3.1.12` for frictionless open-source builds while evaluating a pure-permissive migration if needed. Avoid opening untrusted, attacker-crafted TIFF/ICC files from unknown sources.

## Reporting a Vulnerability

If you discover a security vulnerability in DropPad, please **do not** open a public issue with exploit details. Instead:

1. Report it privately via GitHub Security Advisories on the [DropPad repository](https://github.com/mubashra-daud/DropPad/security/advisories/new).
2. Include steps to reproduce, affected version, and potential impact.

We will acknowledge reports promptly and coordinate a fix before public disclosure.
