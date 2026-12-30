using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DropPad.Platform.Windows;

/// <summary>
/// Renders live page-1 previews and page counts for PDF files using Windows 11's built-in
/// WinRT PdfDocument engine (zero third-party runtime dependencies, 100% local).
/// </summary>
public static class PdfThumbnailProvider
{
    private static readonly ConcurrentDictionary<string, (ImageSource Image, uint PageCount)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxCacheEntries = 128;

    public static bool IsPdfPath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public static async Task<(ImageSource? Image, int PageCount)> RenderFirstPageAsync(string pdfPath, uint targetWidth = 256)
    {
        if (!IsPdfPath(pdfPath) || !File.Exists(pdfPath))
        {
            return (null, 0);
        }

        long stamp = File.GetLastWriteTimeUtc(pdfPath).Ticks;
        string key = $"{pdfPath}|{stamp}|{targetWidth}";
        if (Cache.TryGetValue(key, out var hit))
        {
            return (hit.Image, (int)hit.PageCount);
        }

        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdfPath));
            var pdfDoc = await PdfDocument.LoadFromFileAsync(storageFile);
            if (pdfDoc.PageCount == 0)
            {
                return (null, 0);
            }

            using var page = pdfDoc.GetPage(0);
            using var ras = new InMemoryRandomAccessStream();
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = Math.Clamp(targetWidth, 64u, 720u)
            };

            await page.RenderToStreamAsync(ras, options);
            ras.Seek(0);

            using var netStream = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            if (Cache.Count >= MaxCacheEntries)
            {
                Cache.Clear();
            }

            Cache[key] = (bmp, pdfDoc.PageCount);
            return (bmp, (int)pdfDoc.PageCount);
        }
        catch
        {
            return (null, 0);
        }
    }
}
