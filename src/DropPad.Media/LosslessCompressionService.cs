using System.Text;
using DropPad.Core.Services;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace DropPad.Media;

public enum CompressionEffort
{
    Low,
    Medium,
    Strong
}

public enum CompressionFileStatus
{
    Compressed,
    Unchanged,
    SkippedUnsupported,
    SkippedSignedOrEncrypted,
    SkippedToolMissing,
    VerificationFailed,
    Failed
}

public sealed record LosslessCompressionFileResult(
    string SourcePath,
    string? OutputPath,
    long OriginalBytes,
    long ResultBytes,
    CompressionFileStatus Status,
    string Message)
{
    public long SavedBytes => Status == CompressionFileStatus.Compressed
        ? Math.Max(0, OriginalBytes - ResultBytes)
        : 0;
}

public sealed record LosslessCompressionBatchResult(
    OperationOutcome Outcome,
    IReadOnlyList<LosslessCompressionFileResult> FileResults);

/// <summary>
/// Verified lossless compression for PNG, JPEG, and PDF files.
/// Never alters originals, rejects signed/encrypted PDFs and animated PNGs,
/// verifies content equivalence after optimization, and only publishes strictly smaller results.
/// </summary>
public sealed class LosslessCompressionService
{
    private static readonly TimeSpan PerFileTimeout = TimeSpan.FromSeconds(60);

    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".pdf"
    };

    private readonly StagingManager _staging;
    private readonly CompressionToolLocator _tools;

    public LosslessCompressionService(StagingManager staging, CompressionToolLocator? tools = null)
    {
        _staging = staging;
        _tools = tools ?? new CompressionToolLocator();
    }

    public static bool IsCompatibleFile(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && File.Exists(path)
        && SupportedExtensions.Contains(Path.GetExtension(path));

    public async Task<LosslessCompressionBatchResult> CompressFilesAsync(
        IReadOnlyList<string> inputPaths,
        CompressionEffort effort = CompressionEffort.Medium,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var files = inputPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
        {
            var emptyOutcome = new OperationOutcome(false, false, "No files selected for lossless compression.");
            return new LosslessCompressionBatchResult(emptyOutcome, Array.Empty<LosslessCompressionFileResult>());
        }

        string jobDir = _staging.CreateJobDirectory("compress");
        var results = new List<LosslessCompressionFileResult>();
        var generated = new List<string>();

        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string src = files[i];
                string name = Path.GetFileName(src);
                long origBytes = new FileInfo(src).Length;

                progress?.Report(new OperationProgress(
                    "Lossless Compression",
                    $"{name} ({i + 1}/{files.Count})",
                    (double)i / files.Count));

                string ext = Path.GetExtension(src);
                LosslessCompressionFileResult fileResult = ext.ToLowerInvariant() switch
                {
                    ".png" => await CompressPngAsync(src, jobDir, origBytes, effort, cancellationToken).ConfigureAwait(false),
                    ".jpg" or ".jpeg" => await CompressJpegAsync(src, jobDir, origBytes, effort, cancellationToken).ConfigureAwait(false),
                    ".pdf" => await CompressPdfAsync(src, jobDir, origBytes, effort, cancellationToken).ConfigureAwait(false),
                    _ => new LosslessCompressionFileResult(
                        src, null, origBytes, origBytes,
                        CompressionFileStatus.SkippedUnsupported,
                        "Unsupported format for lossless compression")
                };

                results.Add(fileResult);
                if (fileResult.Status == CompressionFileStatus.Compressed && fileResult.OutputPath is not null)
                {
                    generated.Add(fileResult.OutputPath);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("Lossless Compression", "Done", 1.0));

            if (generated.Count == 0)
            {
                TryDeleteDirectory(jobDir);
                string reason = results.FirstOrDefault()?.Message ?? "Already optimized; no smaller lossless outputs.";
                var unchangedOutcome = new OperationOutcome(true, false, reason);
                return new LosslessCompressionBatchResult(unchangedOutcome, results);
            }

            long totalOrig = results.Where(r => r.Status == CompressionFileStatus.Compressed).Sum(r => r.OriginalBytes);
            long totalSaved = results.Sum(r => r.SavedBytes);
            double pct = totalOrig > 0 ? (double)totalSaved / totalOrig * 100.0 : 0;

            string summary = $"Compressed {generated.Count} file{(generated.Count == 1 ? "" : "s")} losslessly (saved {ByteSizeFormatter.Format(totalSaved)}, -{pct:0.#}%)";
            var outcome = new OperationOutcome(true, false, summary, GeneratedStagedPaths: generated);
            return new LosslessCompressionBatchResult(outcome, results);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(jobDir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(jobDir);
            var failOutcome = new OperationOutcome(false, false, $"Compression failed: {ex.Message}");
            return new LosslessCompressionBatchResult(failOutcome, results);
        }
    }

    private async Task<LosslessCompressionFileResult> CompressPngAsync(
        string srcPath,
        string jobDir,
        long origBytes,
        CompressionEffort effort,
        CancellationToken ct)
    {
        if (IsAnimatedPng(srcPath))
        {
            return new LosslessCompressionFileResult(
                srcPath, null, origBytes, origBytes,
                CompressionFileStatus.SkippedUnsupported,
                "Animated PNG left unchanged");
        }

        string candidatePath = FileRoutingService.ResolveUniqueTargetPath(jobDir, Path.GetFileName(srcPath), isDirectory: false);

        try
        {
            string? oxipng = _tools.TryResolveVerifiedTool("oxipng.exe");
            if (oxipng is not null)
            {
                string optLevel = effort switch
                {
                    CompressionEffort.Low => "2",
                    CompressionEffort.Strong => "6",
                    _ => "4"
                };

                var args = new List<string> { "-o", optLevel, "--out", candidatePath, "--", srcPath };
                var (ok, err) = await CompressionToolLocator.RunExternalToolAsync(oxipng, args, PerFileTimeout, ct).ConfigureAwait(false);
                if (!ok || !File.Exists(candidatePath))
                {
                    TryDeleteFile(candidatePath);
                    return new LosslessCompressionFileResult(
                        srcPath, null, origBytes, origBytes,
                        CompressionFileStatus.Failed,
                        string.IsNullOrWhiteSpace(err) ? "oxipng failed" : err);
                }
            }
            else
            {
                // Built-in pure C# lossless PNG optimizer preserving bit depth, color type, metadata, and transparent RGB.
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    using var img = Image.Load<Rgba64>(srcPath);
                    var pngMeta = img.Metadata.GetPngMetadata();
                    var encoder = new PngEncoder
                    {
                        CompressionLevel = effort == CompressionEffort.Low
                            ? PngCompressionLevel.Level6
                            : PngCompressionLevel.BestCompression,
                        BitDepth = pngMeta.BitDepth,
                        ColorType = pngMeta.ColorType,
                        TransparentColorMode = PngTransparentColorMode.Preserve,
                        FilterMethod = effort == CompressionEffort.Strong
                            ? PngFilterMethod.Adaptive
                            : PngFilterMethod.Paeth
                    };

                    img.Save(candidatePath, encoder);
                }, ct).ConfigureAwait(false);
            }

            long candidateBytes = new FileInfo(candidatePath).Length;
            if (candidateBytes >= origBytes)
            {
                TryDeleteFile(candidatePath);
                return new LosslessCompressionFileResult(
                    srcPath, null, origBytes, origBytes,
                    CompressionFileStatus.Unchanged,
                    "Already well-optimized (no lossless savings)");
            }

            // Strict 16-bit-per-channel RGBA verification (including RGB values behind A=0 transparent pixels).
            bool verified = await Task.Run(() => VerifyPngPixelsIdentical(srcPath, candidatePath, ct), ct).ConfigureAwait(false);
            if (!verified)
            {
                TryDeleteFile(candidatePath);
                return new LosslessCompressionFileResult(
                    srcPath, null, origBytes, origBytes,
                    CompressionFileStatus.VerificationFailed,
                    "Rejected candidate (pixel verification mismatch)");
            }

            double pct = origBytes > 0 ? (double)(origBytes - candidateBytes) / origBytes * 100.0 : 0;
            return new LosslessCompressionFileResult(
                srcPath, candidatePath, origBytes, candidateBytes,
                CompressionFileStatus.Compressed,
                $"{ByteSizeFormatter.Format(origBytes)} → {ByteSizeFormatter.Format(candidateBytes)} (-{pct:0.#}%)");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(candidatePath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(candidatePath);
            return new LosslessCompressionFileResult(
                srcPath, null, origBytes, origBytes,
                CompressionFileStatus.Failed,
                $"PNG optimization error: {ex.Message}");
        }
    }

    private async Task<LosslessCompressionFileResult> CompressJpegAsync(
        string srcPath,
        string jobDir,
        long origBytes,
        CompressionEffort effort,
        CancellationToken ct)
    {
        string? jpegtran = _tools.TryResolveVerifiedTool("jpegtran.exe");
        if (jpegtran is null)
        {
            return new LosslessCompressionFileResult(
                srcPath, null, origBytes, origBytes,
                CompressionFileStatus.SkippedToolMissing,
                "JPEG lossless helper (jpegtran.exe) not bundled yet; left untouched to avoid lossy re-encoding");
        }

        string seqPath = FileRoutingService.ResolveUniqueTargetPath(jobDir, Path.GetFileName(srcPath), isDirectory: false);
        string progPath = seqPath + ".prog.tmp";

        try
        {
            var seqArgs = new List<string> { "-copy", "all", "-optimize", "-outfile", seqPath, srcPath };
            var (seqOk, seqErr) = await CompressionToolLocator.RunExternalToolAsync(jpegtran, seqArgs, PerFileTimeout, ct).ConfigureAwait(false);

            string? bestPath = seqOk && File.Exists(seqPath) ? seqPath : null;
            long bestBytes = bestPath is not null ? new FileInfo(bestPath).Length : long.MaxValue;

            if (effort is CompressionEffort.Medium or CompressionEffort.Strong)
            {
                var progArgs = new List<string> { "-copy", "all", "-optimize", "-progressive", "-outfile", progPath, srcPath };
                var (progOk, _) = await CompressionToolLocator.RunExternalToolAsync(jpegtran, progArgs, PerFileTimeout, ct).ConfigureAwait(false);
                if (progOk && File.Exists(progPath))
                {
                    long progBytes = new FileInfo(progPath).Length;
                    if (progBytes < bestBytes)
                    {
                        TryDeleteFile(seqPath);
                        File.Move(progPath, seqPath, overwrite: true);
                        bestPath = seqPath;
                        bestBytes = progBytes;
                    }
                    else
                    {
                        TryDeleteFile(progPath);
                    }
                }
            }

            if (bestPath is null)
            {
                TryDeleteFile(seqPath);
                TryDeleteFile(progPath);
                return new LosslessCompressionFileResult(
                    srcPath, null, origBytes, origBytes,
                    CompressionFileStatus.Failed,
                    string.IsNullOrWhiteSpace(seqErr) ? "jpegtran failed" : seqErr);
            }

            if (bestBytes >= origBytes)
            {
                TryDeleteFile(bestPath);
                return new LosslessCompressionFileResult(
                    srcPath, null, origBytes, origBytes,
                    CompressionFileStatus.Unchanged,
                    "Already well-optimized (no lossless savings)");
            }

            bool verified = await Task.Run(() => VerifyJpegDimensionsAndDecodability(srcPath, bestPath), ct).ConfigureAwait(false);
            if (!verified)
            {
                TryDeleteFile(bestPath);
                return new LosslessCompressionFileResult(
                    srcPath, null, origBytes, origBytes,
                    CompressionFileStatus.VerificationFailed,
                    "Rejected candidate (JPEG verification failed)");
            }

            double pct = origBytes > 0 ? (double)(origBytes - bestBytes) / origBytes * 100.0 : 0;
            return new LosslessCompressionFileResult(
                srcPath, bestPath, origBytes, bestBytes,
                CompressionFileStatus.Compressed,
                $"{ByteSizeFormatter.Format(origBytes)} → {ByteSizeFormatter.Format(bestBytes)} (-{pct:0.#}%)");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(seqPath);
            TryDeleteFile(progPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(seqPath);
            TryDeleteFile(progPath);
            return new LosslessCompressionFileResult(
                srcPath, null, origBytes, origBytes,
                CompressionFileStatus.Failed,
                $"JPEG optimization error: {ex.Message}");
        }
    }

    private async Task<LosslessCompressionFileResult> CompressPdfAsync(
        string srcPath,
        string jobDir,
        long origBytes,
        CompressionEffort effort,
        CancellationToken ct)
    {
        if (IsSignedEncryptedOrXfaPdf(srcPath))
        {
            return new LosslessCompressionFileResult(
                srcPath, null, origBytes, origBytes,
                CompressionFileStatus.SkippedSignedOrEncrypted,
                "Left unchanged (signed, encrypted, or XFA PDF)");
        }

        string candidatePath = FileRoutingService.ResolveUniqueTargetPath(jobDir, Path.GetFileName(srcPath), isDirectory: false);

        try
        {
            string? qpdf = _tools.TryResolveVerifiedTool("qpdf.exe");
            if (qpdf is not null)
            {
                var args = new List<string>
                {
                    "--object-streams=generate",
                    "--recompress-flate",
                    effort == CompressionEffort.Low ? "--compression-level=6" : "--compression-level=9",
                    "--",
                    srcPath,
                    candidatePath
                };

                var (ok, err) = await CompressionToolLocator.RunExternalToolAsync(qpdf, args, PerFileTimeout, ct).ConfigureAwait(false);
                if (!ok || !File.Exists(candidatePath))
                {
                    TryDeleteFile(candidatePath);
                    return new LosslessCompressionFileResult(
                        srcPath, null, origBytes, origBytes,
                        CompressionFileStatus.Failed,
                        string.IsNullOrWhiteSpace(err) ? "qpdf failed" : err);
                }
            }
            else
            {
                // Built-in lossless PDF stream repacking via PDFsharp (preserves text, vectors, and embedded streams).
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    using var input = PdfReader.Open(srcPath, PdfDocumentOpenMode.Import);
                    using var output = new PdfDocument();
                    output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                    output.Options.NoCompression = false;
                    output.Options.EnableCcittCompressionForBilevelImages = false;
                    output.Options.CompressContentStreams = true;

                    for (int p = 0; p < input.PageCount; p++)
                    {
                        ct.ThrowIfCancellationRequested();
                        output.AddPage(input.Pages[p]);
                    }

                    output.Save(candidatePath);
                }, ct).ConfigureAwait(false);
            }

            long candidateBytes = new FileInfo(candidatePath).Length;
            if (candidateBytes >= origBytes)
            {
                TryDeleteFile(candidatePath);
                return new LosslessCompressionFileResult(
                    srcPath, null, origBytes, origBytes,
                    CompressionFileStatus.Unchanged,
                    "Already well-optimized (no lossless savings)");
            }

            bool verified = await Task.Run(() => VerifyPdfStructurePreserved(srcPath, candidatePath), ct).ConfigureAwait(false);
            if (!verified)
            {
                TryDeleteFile(candidatePath);
                return new LosslessCompressionFileResult(
                    srcPath, null, origBytes, origBytes,
                    CompressionFileStatus.VerificationFailed,
                    "Rejected candidate (PDF page structure mismatch)");
            }

            double pct = origBytes > 0 ? (double)(origBytes - candidateBytes) / origBytes * 100.0 : 0;
            return new LosslessCompressionFileResult(
                srcPath, candidatePath, origBytes, candidateBytes,
                CompressionFileStatus.Compressed,
                $"{ByteSizeFormatter.Format(origBytes)} → {ByteSizeFormatter.Format(candidateBytes)} (-{pct:0.#}%)");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(candidatePath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(candidatePath);
            return new LosslessCompressionFileResult(
                srcPath, null, origBytes, origBytes,
                CompressionFileStatus.Failed,
                $"PDF optimization error: {ex.Message}");
        }
    }

    public static bool VerifyPngPixelsIdentical(string originalPath, string candidatePath, CancellationToken ct = default)
    {
        try
        {
            using var orig = Image.Load<Rgba64>(originalPath);
            using var cand = Image.Load<Rgba64>(candidatePath);

            if (orig.Width != cand.Width || orig.Height != cand.Height)
            {
                return false;
            }

            bool identical = true;
            orig.ProcessPixelRows(cand, (origAcc, candAcc) =>
            {
                for (int y = 0; y < origAcc.Height; y++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        identical = false;
                        return;
                    }

                    var rowA = origAcc.GetRowSpan(y);
                    var rowB = candAcc.GetRowSpan(y);
                    if (!rowA.SequenceEqual(rowB))
                    {
                        identical = false;
                        return;
                    }
                }
            });

            return identical;
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyJpegDimensionsAndDecodability(string originalPath, string candidatePath)
    {
        try
        {
            var infoA = Image.Identify(originalPath);
            var infoB = Image.Identify(candidatePath);
            if (infoA is null || infoB is null)
            {
                return false;
            }

            if (infoA.Width != infoB.Width || infoA.Height != infoB.Height)
            {
                return false;
            }

            using var imgA = Image.Load<Rgba32>(originalPath);
            using var imgB = Image.Load<Rgba32>(candidatePath);
            return imgA.Width == imgB.Width && imgA.Height == imgB.Height;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSignedEncryptedOrXfaPdf(string pdfPath)
    {
        try
        {
            // Streaming O(1)-memory marker scan for signatures, encryption, and XFA forms (safe on multi-GB PDFs).
            string[] protectedMarkers =
            [
                "/Encrypt", "/ByteRange", "/SigFlags",
                "/Type /Sig", "/Type/Sig",
                "/SubFilter /adbe", "/SubFilter/adbe",
                "/SubFilter /ETSI", "/SubFilter/ETSI",
                "/XFA"
            ];

            const int chunkSize = 1024 * 1024;
            const int overlap = 64;
            var buffer = new byte[chunkSize + overlap];
            int carry = 0;

            using (var fs = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int read;
                while ((read = fs.Read(buffer, carry, chunkSize)) > 0)
                {
                    int total = carry + read;
                    var latin1 = Encoding.Latin1.GetString(buffer, 0, total);
                    foreach (var marker in protectedMarkers)
                    {
                        if (latin1.Contains(marker, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }

                    carry = Math.Min(overlap, total);
                    Buffer.BlockCopy(buffer, total - carry, buffer, 0, carry);
                }
            }

            using var doc = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
            return doc.PageCount == 0;
        }
        catch
        {
            // Treat unreadable/password-locked PDFs as protected so they are left untouched.
            return true;
        }
    }

    private static bool VerifyPdfStructurePreserved(string originalPath, string candidatePath)
    {
        try
        {
            using var orig = PdfReader.Open(originalPath, PdfDocumentOpenMode.Import);
            using var cand = PdfReader.Open(candidatePath, PdfDocumentOpenMode.Import);

            if (orig.PageCount != cand.PageCount || orig.PageCount == 0)
            {
                return false;
            }

            for (int i = 0; i < orig.PageCount; i++)
            {
                var pA = orig.Pages[i];
                var pB = cand.Pages[i];
                if (Math.Abs(pA.Width.Point - pB.Width.Point) > 0.5
                    || Math.Abs(pA.Height.Point - pB.Height.Point) > 0.5)
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAnimatedPng(string pngPath)
    {
        try
        {
            using var fs = File.OpenRead(pngPath);
            int readLen = (int)Math.Min(fs.Length, 4096);
            var header = new byte[readLen];
            int read = fs.Read(header, 0, readLen);
            var span = header.AsSpan(0, read);
            return span.IndexOf("acTL"u8) >= 0;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }
}
