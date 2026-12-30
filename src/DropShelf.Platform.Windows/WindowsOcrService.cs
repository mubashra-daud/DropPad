using System.IO;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace DropShelf.Platform.Windows;

public sealed record OcrExtractionResult(bool Succeeded, string ExtractedText, string Summary);

/// <summary>
/// Extracts text from images 100% locally using Windows 11's built-in OcrEngine (zero model downloads).
/// </summary>
public static class WindowsOcrService
{
    public static async Task<OcrExtractionResult> ExtractTextAsync(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return new OcrExtractionResult(false, string.Empty, "Image file not found.");
        }

        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? (OcrEngine.AvailableRecognizerLanguages.Count > 0
                    ? OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0])
                    : null);

            if (engine is null)
            {
                return new OcrExtractionResult(false, string.Empty, "No Windows OCR language pack is installed.");
            }

            using var fileStream = File.OpenRead(imagePath);
            using var randomStream = fileStream.AsRandomAccessStream();

            var decoder = await BitmapDecoder.CreateAsync(randomStream);
            uint width = decoder.PixelWidth;
            uint height = decoder.PixelHeight;
            uint maxDim = OcrEngine.MaxImageDimension;

            SoftwareBitmap bitmap;
            if (width > maxDim || height > maxDim)
            {
                double scale = Math.Min((double)maxDim / width, (double)maxDim / height);
                var transform = new BitmapTransform
                {
                    ScaledWidth = Math.Max(1u, (uint)Math.Round(width * scale)),
                    ScaledHeight = Math.Max(1u, (uint)Math.Round(height * scale)),
                    InterpolationMode = BitmapInterpolationMode.Fant
                };
                bitmap = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);
            }
            else
            {
                bitmap = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    new BitmapTransform(),
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);
            }

            using (bitmap)
            {
                var result = await engine.RecognizeAsync(bitmap);
                var lines = result.Lines
                    .Select(l => l.Text?.Trim())
                    .Where(t => !string.IsNullOrEmpty(t))
                    .ToList();

                string extracted = string.Join(Environment.NewLine, lines);
                if (string.IsNullOrWhiteSpace(extracted))
                {
                    return new OcrExtractionResult(false, string.Empty, "No readable text found in image.");
                }

                return new OcrExtractionResult(
                    true,
                    extracted,
                    $"Extracted {extracted.Length} char{(extracted.Length == 1 ? "" : "s")} ({lines.Count} line{(lines.Count == 1 ? "" : "s")})");
            }
        }
        catch (Exception ex)
        {
            return new OcrExtractionResult(false, string.Empty, $"OCR failed: {ex.Message}");
        }
    }
}
