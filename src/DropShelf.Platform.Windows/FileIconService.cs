using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DropShelf.Platform.Windows.Native;

namespace DropShelf.Platform.Windows;

public static class FileIconService
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? GetIcon(string path, bool isDirectory)
    {
        var ext = isDirectory ? "<DIR>" : Path.GetExtension(path);
        bool usePerFileKey = !isDirectory && (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                                              || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase)
                                              || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase));

        var cacheKey = usePerFileKey ? path : (string.IsNullOrEmpty(ext) ? "<FILE>" : ext);

        return Cache.GetOrAdd(cacheKey, _ => LoadShellIcon(path, isDirectory, usePerFileKey));
    }

    private static ImageSource? LoadShellIcon(string path, bool isDirectory, bool queryActualFile)
    {
        uint flags = Win32Methods.SHGFI_ICON | Win32Methods.SHGFI_LARGEICON;
        uint attrs = isDirectory ? Win32Methods.FILE_ATTRIBUTE_DIRECTORY : Win32Methods.FILE_ATTRIBUTE_NORMAL;

        if (!queryActualFile)
        {
            flags |= Win32Methods.SHGFI_USEFILEATTRIBUTES;
        }

        var result = Win32Methods.SHGetFileInfo(
            path,
            attrs,
            out var shinfo,
            (uint)Marshal.SizeOf<Win32Methods.SHFILEINFO>(),
            flags);

        if (result == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                shinfo.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            Win32Methods.DestroyIcon(shinfo.hIcon);
        }
    }
}
