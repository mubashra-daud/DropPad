using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Decodes modern and Windows-native image formats (AVIF, HEIC, HEIF, ICO, JFIF, JXR, WDP, etc.)
/// via the Windows Imaging Component (WIC) whenever ImageSharp does not natively decode the file.
/// </summary>
public static class WicImageDecoder
{
    public static (int Width, int Height)? TryIdentify(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);

            if (decoder.Frames.Count == 0)
            {
                return null;
            }

            var frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0)
            {
                return null;
            }

            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes the first frame via WIC and returns tightly packed RGBA32 pixels.
    /// </summary>
    public static (int Width, int Height, byte[] RgbaPixels)? TryDecodeRgba32(string path, long maxDecodedPixels)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0)
            {
                return null;
            }

            BitmapSource source = decoder.Frames[0];
            int width = source.PixelWidth;
            int height = source.PixelHeight;
            if (width <= 0 || height <= 0 || (long)width * height > maxDecodedPixels)
            {
                return null;
            }

            if (source.Format != PixelFormats.Bgra32)
            {
                source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            }

            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            source.CopyPixels(pixels, stride, 0);

            // Convert BGRA32 -> RGBA32 in-place
            for (int i = 0; i < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            }

            return (width, height, pixels);
        }
        catch
        {
            return null;
        }
    }
}
