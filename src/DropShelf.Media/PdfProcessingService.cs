using DropShelf.Core.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace DropShelf.Media;

/// <summary>
/// Local PDF manipulation engine: merge PDFs preserving vectors/text, extract/reorder pages,
/// and build compact PDFs from images (embedding unrotated JPEGs directly without recompression).
/// </summary>
public sealed class PdfProcessingService
{
    private readonly StagingManager _staging;

    public PdfProcessingService(StagingManager staging)
    {
        _staging = staging;
    }

    public static bool IsPdfFile(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && File.Exists(path)
        && Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public static int? TryGetPageCount(string pdfPath)
    {
        try
        {
            using var doc = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
            return doc.PageCount;
        }
        catch
        {
            return null;
        }
    }

    public async Task<OperationOutcome> MergePdfsAsync(
        IReadOnlyList<string> pdfPaths,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var valid = pdfPaths
            .Where(IsPdfFile)
            .Select(Path.GetFullPath)
            .ToList();

        if (valid.Count < 2)
        {
            return new OperationOutcome(false, false, "Select at least 2 PDF files to merge.");
        }

        string jobDir = _staging.CreateJobDirectory("pdf-merge");
        string outPath = Path.Combine(jobDir, $"Merged-{DateTime.Now:yyyyMMdd-HHmmss}.pdf");

        try
        {
            int totalPages = 0;

            await Task.Run(() =>
            {
                using var output = new PdfDocument();
                output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                for (int i = 0; i < valid.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string src = valid[i];
                    progress?.Report(new OperationProgress(
                        "Merging PDFs",
                        $"{Path.GetFileName(src)} ({i + 1}/{valid.Count})",
                        (double)i / valid.Count));

                    using var input = PdfReader.Open(src, PdfDocumentOpenMode.Import);
                    for (int p = 0; p < input.PageCount; p++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.AddPage(input.Pages[p]);
                        totalPages++;
                    }
                }

                output.Save(outPath);
            }, cancellationToken).ConfigureAwait(false);

            progress?.Report(new OperationProgress("Merging PDFs", "Done", 1.0));
            long bytes = new FileInfo(outPath).Length;

            return new OperationOutcome(
                Succeeded: true,
                WasCanceled: false,
                Summary: $"Merged {valid.Count} PDFs ({totalPages} pages, {ByteSizeFormatter.Format(bytes)})",
                GeneratedStagedPaths: [outPath]);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(jobDir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(jobDir);
            return new OperationOutcome(false, false, $"PDF merge failed: {ex.Message}");
        }
    }

    public async Task<OperationOutcome> ExtractPagesAsync(
        string pdfPath,
        string pageRangeExpression,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsPdfFile(pdfPath))
        {
            return new OperationOutcome(false, false, "Select a valid PDF file.");
        }

        string jobDir = _staging.CreateJobDirectory("pdf-extract");
        string stem = Path.GetFileNameWithoutExtension(pdfPath);
        string outPath = Path.Combine(jobDir, $"{stem}-pages.pdf");

        try
        {
            int extractedCount = 0;
            string? validationError = null;

            await Task.Run(() =>
            {
                using var input = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
                var parsed = PdfPageRangeParser.Parse(pageRangeExpression, input.PageCount);
                if (!parsed.IsValid)
                {
                    validationError = parsed.ErrorMessage;
                    return;
                }

                using var output = new PdfDocument();
                output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                for (int i = 0; i < parsed.ZeroBasedPageIndices.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int pageIndex = parsed.ZeroBasedPageIndices[i];
                    progress?.Report(new OperationProgress(
                        "Extracting PDF Pages",
                        $"Page {pageIndex + 1} ({i + 1}/{parsed.ZeroBasedPageIndices.Count})",
                        (double)i / parsed.ZeroBasedPageIndices.Count));

                    output.AddPage(input.Pages[pageIndex]);
                    extractedCount++;
                }

                output.Save(outPath);
            }, cancellationToken).ConfigureAwait(false);

            if (validationError is not null)
            {
                TryDeleteDirectory(jobDir);
                return new OperationOutcome(false, false, validationError);
            }

            progress?.Report(new OperationProgress("Extracting PDF Pages", "Done", 1.0));
            long bytes = new FileInfo(outPath).Length;

            return new OperationOutcome(
                Succeeded: true,
                WasCanceled: false,
                Summary: $"Extracted {extractedCount} page{(extractedCount == 1 ? "" : "s")} ({ByteSizeFormatter.Format(bytes)})",
                GeneratedStagedPaths: [outPath]);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(jobDir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(jobDir);
            return new OperationOutcome(false, false, $"PDF page extract failed: {ex.Message}");
        }
    }

    public async Task<OperationOutcome> ImagesToPdfAsync(
        IReadOnlyList<string> imagePaths,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var valid = imagePaths
            .Where(ImageProcessingService.IsSupportedImageFile)
            .Select(Path.GetFullPath)
            .ToList();

        if (valid.Count == 0)
        {
            return new OperationOutcome(false, false, "Select at least 1 supported image to build a PDF.");
        }

        string jobDir = _staging.CreateJobDirectory("img-to-pdf");
        string outName = valid.Count == 1
            ? $"{Path.GetFileNameWithoutExtension(valid[0])}.pdf"
            : $"Images-{DateTime.Now:yyyyMMdd-HHmmss}.pdf";
        string outPath = Path.Combine(jobDir, outName);

        try
        {
            await Task.Run(() =>
            {
                using var doc = new PdfDocument();
                doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                for (int i = 0; i < valid.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string imgPath = valid[i];
                    progress?.Report(new OperationProgress(
                        "Creating PDF from Images",
                        $"{Path.GetFileName(imgPath)} ({i + 1}/{valid.Count})",
                        (double)i / valid.Count));

                    using var xImage = LoadXImagePreservingJpegIfPossible(imgPath);
                    var page = doc.AddPage();
                    page.Width = XUnit.FromPoint(xImage.PointWidth);
                    page.Height = XUnit.FromPoint(xImage.PointHeight);

                    using var gfx = XGraphics.FromPdfPage(page);
                    gfx.DrawImage(xImage, 0, 0, page.Width.Point, page.Height.Point);
                }

                doc.Save(outPath);
            }, cancellationToken).ConfigureAwait(false);

            progress?.Report(new OperationProgress("Creating PDF from Images", "Done", 1.0));
            long bytes = new FileInfo(outPath).Length;

            return new OperationOutcome(
                Succeeded: true,
                WasCanceled: false,
                Summary: $"Created {outName} ({valid.Count} page{(valid.Count == 1 ? "" : "s")}, {ByteSizeFormatter.Format(bytes)})",
                GeneratedStagedPaths: [outPath]);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(jobDir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(jobDir);
            return new OperationOutcome(false, false, $"Images to PDF failed: {ex.Message}");
        }
    }

    private static XImage LoadXImagePreservingJpegIfPossible(string imagePath)
    {
        var ext = Path.GetExtension(imagePath);
        if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            // Embed normal-orientation JPEGs directly without recompression!
            var info = Image.Identify(imagePath);
            ushort orientation = 1;
            if (info?.Metadata.ExifProfile is { } exif
                && exif.TryGetValue(ExifTag.Orientation, out var val))
            {
                orientation = val.Value;
            }

            if (orientation <= 1)
            {
                try
                {
                    return XImage.FromFile(imagePath);
                }
                catch
                {
                    // Fall back to normalized stream if JPEG uses an unusual colorspace/variant.
                }
            }
        }

        using var img = ImageProcessingService.TryLoadRgba32(imagePath)
            ?? throw new InvalidOperationException(ImageProcessingService.FormatDecodeError(imagePath));
        img.Mutate(ctx => ctx.AutoOrient());
        var ms = new MemoryStream();
        img.Save(ms, new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression });
        ms.Position = 0;
        return XImage.FromStream(ms);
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
