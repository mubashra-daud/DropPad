using DropShelf.Core.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace DropShelf.Media;

public enum ImageOutputFormat
{
    Png,
    Jpeg,
    Webp,
    Bmp,
    Tiff,
    Gif
}

public enum ImageResizeMode
{
    Original,
    BoundingBox,
    Percentage
}

public sealed record ImageEditOptions
{
    public ImageOutputFormat OutputFormat { get; init; } = ImageOutputFormat.Png;
    public int LossyQuality { get; init; } = 85;
    public ImageResizeMode ResizeMode { get; init; } = ImageResizeMode.Original;
    public int? MaxWidth { get; init; }
    public int? MaxHeight { get; init; }
    public double Percentage { get; init; } = 100.0;
    public bool AllowEnlargement { get; init; } = false;
    public bool KeepIdentifyingMetadata { get; init; } = false;
    public bool FlattenTransparency { get; init; } = true;
    public bool FlattenAnimatedFrames { get; init; } = false;
}

public sealed class ImageProcessingService
{
    /// <summary>
    /// Guardrail against decompression bombs (~400 MB RGBA decoded buffer).
    /// </summary>
    public const long MaxDecodedPixels = 100_000_000L;

    public static readonly HashSet<string> SupportedInputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".jpe", ".webp", ".bmp", ".dib",
        ".gif", ".tif", ".tiff", ".tga", ".qoi", ".pbm",
        ".avif", ".heic", ".heif", ".ico", ".jxr", ".wdp", ".hdp"
    };

    /// <summary>
    /// Optional platform-level fallback identifier (e.g., Windows WIC for AVIF/HEIC/ICO).
    /// </summary>
    public static Func<string, (int Width, int Height)?>? FallbackIdentifier { get; set; }

    /// <summary>
    /// Optional platform-level fallback decoder returning (Width, Height, RgbaPixels).
    /// </summary>
    public static Func<string, long, (int Width, int Height, byte[] RgbaPixels)?>? FallbackDecoder { get; set; }

    private readonly StagingManager _staging;

    public ImageProcessingService(StagingManager staging)
    {
        _staging = staging;
    }

    public static bool IsSupportedImageFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        if (SupportedInputExtensions.Contains(Path.GetExtension(path)))
        {
            return true;
        }

        // Also detect valid images with missing or unusual extensions via magic bytes / WIC.
        return TryIdentifyDimensions(path) is not null;
    }

    public static (int Width, int Height)? TryIdentifyDimensions(string path)
    {
        try
        {
            var info = Image.Identify(path);
            if (info is not null && info.Width > 0 && info.Height > 0)
            {
                return (info.Width, info.Height);
            }
        }
        catch
        {
            // Fall through to platform decoder.
        }

        return FallbackIdentifier?.Invoke(path);
    }

    public static Image<Rgba32>? TryLoadRgba32(string path)
    {
        try
        {
            return Image.Load<Rgba32>(path);
        }
        catch
        {
            // Fall back to Windows WIC decoder (AVIF, HEIC, HEIF, ICO, etc.).
        }

        var decoded = FallbackDecoder?.Invoke(path, MaxDecodedPixels);
        if (decoded is null)
        {
            return null;
        }

        var (width, height, rgba) = decoded.Value;
        return Image.LoadPixelData<Rgba32>(rgba, width, height);
    }

    public static (int Width, int Height) ComputeTargetDimensions(
        int sourceWidth,
        int sourceHeight,
        ImageEditOptions options)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            return (sourceWidth, sourceHeight);
        }

        if (options.ResizeMode == ImageResizeMode.Original)
        {
            return (sourceWidth, sourceHeight);
        }

        if (options.ResizeMode == ImageResizeMode.Percentage)
        {
            double scale = Math.Clamp(options.Percentage, 1.0, 400.0) / 100.0;
            if (!options.AllowEnlargement && scale > 1.0)
            {
                scale = 1.0;
            }

            return (
                Math.Max(1, (int)Math.Round(sourceWidth * scale)),
                Math.Max(1, (int)Math.Round(sourceHeight * scale)));
        }

        // BoundingBox mode preserving aspect ratio
        double scaleW = options.MaxWidth is > 0 ? (double)options.MaxWidth.Value / sourceWidth : double.PositiveInfinity;
        double scaleH = options.MaxHeight is > 0 ? (double)options.MaxHeight.Value / sourceHeight : double.PositiveInfinity;
        double factor = Math.Min(scaleW, scaleH);

        if (double.IsInfinity(factor) || double.IsNaN(factor))
        {
            return (sourceWidth, sourceHeight);
        }

        if (!options.AllowEnlargement && factor > 1.0)
        {
            factor = 1.0;
        }

        return (
            Math.Max(1, (int)Math.Round(sourceWidth * factor)),
            Math.Max(1, (int)Math.Round(sourceHeight * factor)));
    }

    public async Task<OperationOutcome> ProcessImagesAsync(
        IReadOnlyList<string> inputPaths,
        ImageEditOptions options,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var valid = inputPaths
            .Where(IsSupportedImageFile)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (valid.Count == 0)
        {
            return new OperationOutcome(false, false, "No supported image files selected.");
        }

        string jobDir = _staging.CreateJobDirectory("img");
        var generated = new List<string>();
        var warnings = new List<string>();

        try
        {
            await Task.Run(() =>
            {
                for (int i = 0; i < valid.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string srcPath = valid[i];
                    string name = Path.GetFileName(srcPath);

                    progress?.Report(new OperationProgress(
                        "Processing Images",
                        $"{name} ({i + 1}/{valid.Count})",
                        (double)i / valid.Count));

                    var dims = TryIdentifyDimensions(srcPath);
                    if (dims is null)
                    {
                        warnings.Add(FormatDecodeError(srcPath));
                        continue;
                    }

                    long decodedPixels = (long)dims.Value.Width * dims.Value.Height;
                    if (decodedPixels > MaxDecodedPixels)
                    {
                        warnings.Add($"{name}: exceeds 100 MP safety limit ({dims.Value.Width}x{dims.Value.Height})");
                        continue;
                    }

                    using var image = TryLoadRgba32(srcPath);
                    if (image is null)
                    {
                        warnings.Add(FormatDecodeError(srcPath));
                        continue;
                    }

                    bool isAnimated = image.Frames.Count > 1;
                    bool targetSupportsAnimation = options.OutputFormat is ImageOutputFormat.Gif or ImageOutputFormat.Webp;
                    if (isAnimated && !targetSupportsAnimation)
                    {
                        if (!options.FlattenAnimatedFrames)
                        {
                            warnings.Add($"{name}: animated image requires 'Flatten animated frames' to export as {options.OutputFormat}");
                            continue;
                        }

                        while (image.Frames.Count > 1)
                        {
                            image.Frames.RemoveFrame(image.Frames.Count - 1);
                        }
                    }

                    bool targetDropsAlpha = options.OutputFormat is ImageOutputFormat.Jpeg or ImageOutputFormat.Bmp;
                    if (targetDropsAlpha && HasTransparency(image))
                    {
                        if (!options.FlattenTransparency)
                        {
                            warnings.Add($"{name}: transparent image requires 'Flatten transparency' to export as {options.OutputFormat}");
                            continue;
                        }

                        image.Mutate(ctx => ctx.BackgroundColor(Color.White));
                    }

                    // Apply EXIF orientation directly to pixels before optionally stripping EXIF metadata.
                    image.Mutate(ctx => ctx.AutoOrient());

                    var (targetW, targetH) = ComputeTargetDimensions(image.Width, image.Height, options);
                    if (targetW != image.Width || targetH != image.Height)
                    {
                        image.Mutate(ctx => ctx.Resize(new ResizeOptions
                        {
                            Size = new Size(targetW, targetH),
                            Mode = ResizeMode.Stretch,
                            Sampler = KnownResamplers.Lanczos3
                        }));
                    }

                    if (!options.KeepIdentifyingMetadata)
                    {
                        // Strip identifying metadata (EXIF/GPS/XMP/IPTC) while keeping ICC color profile intact.
                        image.Metadata.ExifProfile = null;
                        image.Metadata.XmpProfile = null;
                        image.Metadata.IptcProfile = null;
                    }

                    string outExt = GetExtension(options.OutputFormat);
                    string stem = Path.GetFileNameWithoutExtension(srcPath);
                    string outPath = FileRoutingService.ResolveUniqueTargetPath(jobDir, $"{stem}{outExt}", isDirectory: false);

                    IImageEncoder encoder = BuildEncoder(options);
                    image.Save(outPath, encoder);
                    generated.Add(outPath);
                }
            }, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("Processing Images", "Done", 1.0));

            if (generated.Count == 0)
            {
                TryDeleteDirectory(jobDir);
                string detail = warnings.Count > 0 ? warnings[0] : "No images were converted.";
                return new OperationOutcome(false, false, detail);
            }

            string summary = warnings.Count > 0
                ? $"Converted {generated.Count} image{(generated.Count == 1 ? "" : "s")} ({warnings.Count} skipped: {warnings[0]})"
                : $"Converted {generated.Count} image{(generated.Count == 1 ? "" : "s")} to {options.OutputFormat.ToString().ToUpperInvariant()}";

            return new OperationOutcome(true, false, summary, GeneratedStagedPaths: generated);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(jobDir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(jobDir);
            return new OperationOutcome(false, false, $"Image processing failed: {ex.Message}");
        }
    }

    private static bool HasTransparency(Image<Rgba32> image)
    {
        bool found = false;
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height && !found; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    if (row[x].A < 255)
                    {
                        found = true;
                        break;
                    }
                }
            }
        });
        return found;
    }

    private static IImageEncoder BuildEncoder(ImageEditOptions options)
    {
        int q = Math.Clamp(options.LossyQuality, 1, 100);
        return options.OutputFormat switch
        {
            ImageOutputFormat.Jpeg => new JpegEncoder { Quality = q },
            ImageOutputFormat.Webp => new WebpEncoder { Quality = q, FileFormat = WebpFileFormatType.Lossy },
            ImageOutputFormat.Bmp => new BmpEncoder(),
            ImageOutputFormat.Tiff => new TiffEncoder(),
            ImageOutputFormat.Gif => new GifEncoder(),
            _ => new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression }
        };
    }

    private static string GetExtension(ImageOutputFormat format) => format switch
    {
        ImageOutputFormat.Jpeg => ".jpg",
        ImageOutputFormat.Webp => ".webp",
        ImageOutputFormat.Bmp => ".bmp",
        ImageOutputFormat.Tiff => ".tiff",
        ImageOutputFormat.Gif => ".gif",
        _ => ".png"
    };

    public static string FormatDecodeError(string path)
    {
        string name = Path.GetFileName(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".avif" => $"{name}: could not decode AVIF (install Microsoft Store 'AV1 Video Extension' or convert to PNG/JPG).",
            ".heic" or ".heif" => $"{name}: could not decode HEIC/HEIF (install Microsoft Store 'HEIF Image Extensions' or convert to PNG/JPG).",
            _ => $"{name}: unsupported or unreadable image file."
        };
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
