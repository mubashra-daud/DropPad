using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DropShelf.Platform.Windows.Native;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Loads rich native Windows Explorer thumbnails (images, PDFs, videos, Office docs)
/// asynchronously via COM IShellItemImageFactory, with bounded caching and fallback to shell icons.
/// </summary>
public static class ShellThumbnailProvider
{
    private static readonly Guid ShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxCacheEntries = 256;

    public static Task<ImageSource?> GetThumbnailAsync(string path, int pixelSize = 96, bool thumbnailOnlyFirst = true)
    {
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            return Task.FromResult<ImageSource?>(null);
        }

        long stamp = GetTimestampTicks(path);
        string cacheKey = $"{path}|{stamp}|{pixelSize}";

        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            return Task.FromResult<ImageSource?>(cached);
        }

        return Task.Run(() =>
        {
            var bmp = LoadShellThumbnail(path, pixelSize, thumbnailOnlyFirst);
            if (bmp is not null)
            {
                if (Cache.Count >= MaxCacheEntries)
                {
                    Cache.Clear();
                }

                Cache[cacheKey] = bmp;
            }

            return bmp;
        });
    }

    private static ImageSource? LoadShellThumbnail(string path, int pixelSize, bool thumbnailOnlyFirst)
    {
        Win32Methods.IShellItemImageFactory? factory = null;
        try
        {
            int hr = Win32Methods.SHCreateItemFromParsingName(
                path,
                IntPtr.Zero,
                ShellItemImageFactoryGuid,
                out factory);

            if (hr != 0 || factory is null)
            {
                return null;
            }

            var size = new Win32Methods.SIZE { cx = pixelSize, cy = pixelSize };
            IntPtr hBitmap = IntPtr.Zero;

            if (thumbnailOnlyFirst)
            {
                hr = factory.GetImage(
                    size,
                    Win32Methods.SIIGBF.BIGGERSIZEOK | Win32Methods.SIIGBF.THUMBNAILONLY,
                    out hBitmap);
            }

            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                hr = factory.GetImage(
                    size,
                    Win32Methods.SIIGBF.BIGGERSIZEOK | Win32Methods.SIIGBF.RESIZETOFIT,
                    out hBitmap);
            }

            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                Win32Methods.DeleteObject(hBitmap);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (factory is not null)
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    private static long GetTimestampTicks(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return File.GetLastWriteTimeUtc(path).Ticks;
            }

            if (Directory.Exists(path))
            {
                return Directory.GetLastWriteTimeUtc(path).Ticks;
            }
        }
        catch
        {
        }

        return 0;
    }
}
