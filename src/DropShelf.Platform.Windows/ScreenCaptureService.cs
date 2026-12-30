using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using DropShelf.Core.Services;
using DropShelf.Platform.Windows.Native;
using Forms = System.Windows.Forms;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Captures a frozen full-resolution virtual-screen snapshot across all monitors and crops exact physical pixels to PNG.
/// </summary>
public sealed class VirtualScreenSnapshot : IDisposable
{
    public VirtualScreenSnapshot(Rectangle virtualBoundsPixels, Bitmap fullBitmap, BitmapSource previewSource)
    {
        VirtualBoundsPixels = virtualBoundsPixels;
        FullBitmap = fullBitmap;
        PreviewSource = previewSource;
    }

    public Rectangle VirtualBoundsPixels { get; }
    public Bitmap FullBitmap { get; }
    public BitmapSource PreviewSource { get; }

    /// <summary>
    /// Crops a rectangle specified in normalized [0..1] coordinates relative to the virtual screen,
    /// saves it as a lossless PNG in staging, and returns the staged file path.
    /// </summary>
    public string SaveNormalizedCropToStaging(Rect normalizedRect, StagingManager staging)
    {
        int x = Math.Clamp((int)Math.Round(normalizedRect.X * FullBitmap.Width), 0, FullBitmap.Width - 1);
        int y = Math.Clamp((int)Math.Round(normalizedRect.Y * FullBitmap.Height), 0, FullBitmap.Height - 1);
        int w = Math.Clamp((int)Math.Round(normalizedRect.Width * FullBitmap.Width), 1, FullBitmap.Width - x);
        int h = Math.Clamp((int)Math.Round(normalizedRect.Height * FullBitmap.Height), 1, FullBitmap.Height - y);

        var cropRect = new Rectangle(x, y, w, h);
        using var cropped = FullBitmap.Clone(cropRect, PixelFormat.Format32bppArgb);

        string jobDir = staging.CreateJobDirectory("snip");
        string fileName = $"Screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png";
        string outPath = Path.Combine(jobDir, fileName);
        cropped.Save(outPath, ImageFormat.Png);
        return outPath;
    }

    public void Dispose() => FullBitmap.Dispose();
}

public static class ScreenCaptureService
{
    public static VirtualScreenSnapshot CaptureVirtualScreen()
    {
        var bounds = Forms.SystemInformation.VirtualScreen;
        int width = Math.Max(1, bounds.Width);
        int height = Math.Max(1, bounds.Height);

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);
        }

        IntPtr hBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return new VirtualScreenSnapshot(bounds, bitmap, source);
        }
        finally
        {
            Win32Methods.DeleteObject(hBitmap);
        }
    }
}
