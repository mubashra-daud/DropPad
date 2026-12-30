using DropPad.Core.Services;
using DropPad.Media;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace DropPad.Media.Tests;

public sealed class MediaToolsTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _stagingRoot;
    private readonly StagingManager _staging;

    public MediaToolsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dropshelf-media-{Guid.NewGuid():N}");
        _stagingRoot = Path.Combine(_tempRoot, "Staging");
        Directory.CreateDirectory(_stagingRoot);
        _staging = new StagingManager(_stagingRoot);
    }

    [Fact]
    public void PageRangeParser_ParsesReorderedRepeatedAndDescendingRanges()
    {
        var res = PdfPageRangeParser.Parse("3, 1, 5-7, 4-3", totalPages: 8);
        Assert.True(res.IsValid);
        Assert.Equal([2, 0, 4, 5, 6, 3, 2], res.ZeroBasedPageIndices);

        var bad = PdfPageRangeParser.Parse("1, 9", totalPages: 8);
        Assert.False(bad.IsValid);
        Assert.NotNull(bad.ErrorMessage);
    }

    [Fact]
    public void ImageProcessing_ComputeTargetDimensions_RespectsNoEnlargeDefault()
    {
        var optsNoUp = new ImageEditOptions
        {
            ResizeMode = ImageResizeMode.BoundingBox,
            MaxWidth = 2000,
            MaxHeight = 2000,
            AllowEnlargement = false
        };
        Assert.Equal((800, 400), ImageProcessingService.ComputeTargetDimensions(800, 400, optsNoUp));

        var optsShrink = new ImageEditOptions
        {
            ResizeMode = ImageResizeMode.BoundingBox,
            MaxWidth = 400,
            MaxHeight = 400,
            AllowEnlargement = false
        };
        Assert.Equal((400, 200), ImageProcessingService.ComputeTargetDimensions(800, 400, optsShrink));
    }

    [Fact]
    public async Task ImageProcessing_StripsExifByDefaultAndAppliesOrientation()
    {
        var src = Path.Combine(_tempRoot, "rotated.jpg");
        using (var img = new Image<Rgba32>(120, 60, Color.CornflowerBlue))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6); // 90 deg CW -> becomes 60x120
            exif.SetValue(ExifTag.Software, "SecretCameraApp");
            img.Metadata.ExifProfile = exif;
            img.SaveAsJpeg(src);
        }

        var svc = new ImageProcessingService(_staging);
        var outcome = await svc.ProcessImagesAsync([src], new ImageEditOptions
        {
            OutputFormat = ImageOutputFormat.Png,
            KeepIdentifyingMetadata = false
        });

        Assert.True(outcome.Succeeded);
        var outPath = Assert.Single(outcome.GeneratedStagedPaths!);
        Assert.True(_staging.IsInsideStaging(outPath));

        using var outImg = Image.Load<Rgba32>(outPath);
        Assert.Equal(60, outImg.Width);
        Assert.Equal(120, outImg.Height);
        Assert.Null(outImg.Metadata.ExifProfile);
    }

    [Fact]
    public async Task LosslessCompression_CompressesUncompressedPngAndVerifiesHiddenTransparentRgb()
    {
        var src = Path.Combine(_tempRoot, "uncompressed.png");
        using (var img = new Image<Rgba32>(64, 64))
        {
            // Include fully transparent pixels with non-zero RGB values to assert TransparentColorMode.Preserve!
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    img[x, y] = (x + y) % 2 == 0
                        ? new Rgba32(123, 45, 67, 0)
                        : new Rgba32(20, 140, 220, 255);
                }
            }

            // Save with NoCompression so BestCompression guarantees real lossless savings.
            img.Save(src, new PngEncoder
            {
                CompressionLevel = PngCompressionLevel.NoCompression,
                TransparentColorMode = PngTransparentColorMode.Preserve
            });
        }

        var svc = new LosslessCompressionService(_staging);
        var batch = await svc.CompressFilesAsync([src], CompressionEffort.Medium);

        Assert.True(batch.Outcome.Succeeded);
        var fileResult = Assert.Single(batch.FileResults);
        Assert.Equal(CompressionFileStatus.Compressed, fileResult.Status);
        Assert.NotNull(fileResult.OutputPath);
        Assert.True(fileResult.ResultBytes < fileResult.OriginalBytes);
        Assert.True(LosslessCompressionService.VerifyPngPixelsIdentical(src, fileResult.OutputPath!));
    }

    [Fact]
    public async Task PdfProcessing_MergeExtractAndImagesToPdf_WorkEndToEnd()
    {
        var pdfA = CreateSamplePdf("a.pdf", pageCount: 2, widthPt: 200, heightPt: 300);
        var pdfB = CreateSamplePdf("b.pdf", pageCount: 3, widthPt: 250, heightPt: 350);

        var pdfSvc = new PdfProcessingService(_staging);

        // Merge
        var mergeOutcome = await pdfSvc.MergePdfsAsync([pdfA, pdfB]);
        Assert.True(mergeOutcome.Succeeded);
        var mergedPath = Assert.Single(mergeOutcome.GeneratedStagedPaths!);
        Assert.Equal(5, PdfProcessingService.TryGetPageCount(mergedPath));

        // Extract & reorder
        var extractOutcome = await pdfSvc.ExtractPagesAsync(mergedPath, "5, 1, 2-3");
        Assert.True(extractOutcome.Succeeded);
        var extractedPath = Assert.Single(extractOutcome.GeneratedStagedPaths!);
        Assert.Equal(4, PdfProcessingService.TryGetPageCount(extractedPath));

        // Images to PDF
        var img1 = Path.Combine(_tempRoot, "slide1.jpg");
        var img2 = Path.Combine(_tempRoot, "slide2.png");
        using (var i1 = new Image<Rgba32>(100, 80, Color.Orange)) i1.SaveAsJpeg(img1);
        using (var i2 = new Image<Rgba32>(120, 90, Color.Teal)) i2.SaveAsPng(img2);

        var imgPdfOutcome = await pdfSvc.ImagesToPdfAsync([img1, img2]);
        Assert.True(imgPdfOutcome.Succeeded);
        var imgPdfPath = Assert.Single(imgPdfOutcome.GeneratedStagedPaths!);
        Assert.Equal(2, PdfProcessingService.TryGetPageCount(imgPdfPath));
    }

    [Fact]
    public async Task LosslessCompression_RejectsSignedPdfMarkerAndLeavesUntouched()
    {
        var fakeSignedPdf = Path.Combine(_tempRoot, "signed.pdf");
        File.WriteAllText(fakeSignedPdf, "%PDF-1.7\n1 0 obj << /Type /Sig /ByteRange [0 10 20 30] >> endobj\n%%EOF");

        Assert.True(LosslessCompressionService.IsSignedEncryptedOrXfaPdf(fakeSignedPdf));

        var svc = new LosslessCompressionService(_staging);
        var batch = await svc.CompressFilesAsync([fakeSignedPdf]);

        var res = Assert.Single(batch.FileResults);
        Assert.Equal(CompressionFileStatus.SkippedSignedOrEncrypted, res.Status);
        Assert.Null(res.OutputPath);
    }

    [Fact]
    public async Task ImageProcessing_SupportsJfifExtensionlessAndFallbackDecodedAvif()
    {
        var jfifPath = Path.Combine(_tempRoot, "photo.jfif");
        var extensionlessPath = Path.Combine(_tempRoot, "raw_image_file");
        using (var img = new Image<Rgba32>(16, 12, Color.Coral))
        {
            img.SaveAsJpeg(jfifPath);
            img.SaveAsPng(extensionlessPath);
        }

        Assert.True(ImageProcessingService.IsSupportedImageFile(jfifPath));
        Assert.True(ImageProcessingService.IsSupportedImageFile(extensionlessPath));

        var fakeAvifPath = Path.Combine(_tempRoot, "broom.avif");
        File.WriteAllBytes(fakeAvifPath, [0x00, 0x00, 0x00, 0x1C]);

        var prevId = ImageProcessingService.FallbackIdentifier;
        var prevDec = ImageProcessingService.FallbackDecoder;
        try
        {
            ImageProcessingService.FallbackIdentifier = p =>
                p.Equals(fakeAvifPath, StringComparison.OrdinalIgnoreCase) ? (4, 4) : null;
            ImageProcessingService.FallbackDecoder = (p, _) =>
                p.Equals(fakeAvifPath, StringComparison.OrdinalIgnoreCase)
                    ? (4, 4, new byte[4 * 4 * 4])
                    : null;

            var svc = new ImageProcessingService(_staging);
            var outcome = await svc.ProcessImagesAsync([jfifPath, extensionlessPath, fakeAvifPath], new ImageEditOptions
            {
                OutputFormat = ImageOutputFormat.Png
            });

            Assert.True(outcome.Succeeded);
            Assert.NotNull(outcome.GeneratedStagedPaths);
            Assert.Equal(3, outcome.GeneratedStagedPaths!.Count);
        }
        finally
        {
            ImageProcessingService.FallbackIdentifier = prevId;
            ImageProcessingService.FallbackDecoder = prevDec;
        }
    }

    [Fact]
    public void CompressionToolLocator_FailsClosedWhenManifestMissingOrMismatched()
    {
        var toolsDir = Path.Combine(_tempRoot, "tools-audit");
        Directory.CreateDirectory(toolsDir);
        var fakeExe = Path.Combine(toolsDir, "oxipng.exe");
        File.WriteAllText(fakeExe, "not-a-real-binary");

        var locator = new CompressionToolLocator(toolsDir);

        // Without manifest.json, must refuse to execute!
        Assert.Null(locator.TryResolveVerifiedTool("oxipng.exe"));

        // With wrong hash, must refuse to execute!
        File.WriteAllText(Path.Combine(toolsDir, "manifest.json"),
            """{"Sha256ByFileName":{"oxipng.exe":"0000000000000000000000000000000000000000000000000000000000000000"}}""");
        Assert.Null(locator.TryResolveVerifiedTool("oxipng.exe"));

        // With exact SHA-256 hash, resolves cleanly.
        string exactHash = CompressionToolLocator.ComputeSha256Hex(fakeExe);
        File.WriteAllText(Path.Combine(toolsDir, "manifest.json"),
            $"{{\"Sha256ByFileName\":{{\"oxipng.exe\":\"{exactHash}\"}}}}");
        Assert.Equal(fakeExe, locator.TryResolveVerifiedTool("oxipng.exe"));
    }

    private string CreateSamplePdf(string fileName, int pageCount, double widthPt, double heightPt)
    {
        var path = Path.Combine(_tempRoot, fileName);
        using var doc = new PdfDocument();
        for (int i = 0; i < pageCount; i++)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(widthPt);
            page.Height = XUnit.FromPoint(heightPt);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawRectangle(XBrushes.SteelBlue, 10, 10, widthPt - 20, heightPt - 20);
        }

        doc.Save(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }
}
