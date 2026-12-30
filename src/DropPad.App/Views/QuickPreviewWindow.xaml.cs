using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DropPad.Core.Models;
using DropPad.Core.Services;
using DropPad.Platform.Windows;

namespace DropPad.App.Views;

public partial class QuickPreviewWindow : Window
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".jpe", ".bmp", ".gif", ".webp", ".ico", ".tif", ".tiff", ".avif", ".heic", ".heif", ".jxr", ".wdp"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".jsonl", ".xml", ".yaml", ".yml", ".csv", ".tsv", ".log", ".ini", ".cfg", ".conf", ".toml", ".properties",
        ".cs", ".xaml", ".csproj", ".sln", ".fs", ".vb", ".py", ".ipynb", ".r", ".rmd", ".qmd", ".js", ".mjs", ".cjs", ".ts", ".jsx", ".tsx", ".vue", ".svelte",
        ".html", ".htm", ".css", ".scss", ".less", ".svg", ".ps1", ".psm1", ".sh", ".bash", ".zsh", ".bat", ".cmd", ".sql", ".swift", ".c", ".cpp", ".cc",
        ".h", ".hpp", ".rs", ".go", ".java", ".kt", ".kts", ".gradle", ".rb", ".php", ".dart", ".lua", ".pl", ".tex", ".bib", ".dockerfile", ".gitignore", ".env"
    };

    private const int MaxTextPreviewBytes = 32 * 1024;

    private ShelfItem? _currentItem;
    private bool _isDarkTheme;

    public event EventHandler<string>? OcrImageRequested;

    public QuickPreviewWindow(bool isDarkTheme)
    {
        InitializeComponent();
        _isDarkTheme = isDarkTheme;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        FloatingWindowHelper.ConfigureFloatingPanel(this, _isDarkTheme, allowActivation: true);
    }

    public void RefreshBackdrop(bool isDarkTheme)
    {
        _isDarkTheme = isDarkTheme;
        FloatingWindowHelper.ApplyBackdrop(this, isDarkTheme);
    }

    public async Task ShowForItemAsync(ShelfItem item, Window anchorWindow, DockEdge edge)
    {
        _currentItem = item;

        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        TextPreviewScroller.Visibility = Visibility.Collapsed;
        StackPreviewScroller.Visibility = Visibility.Collapsed;
        OcrBtn.Visibility = Visibility.Collapsed;

        TitleText.Text = item.DisplayName;

        if (item.IsSmartContent)
        {
            RevealBtn.Visibility = Visibility.Collapsed;
            OpenBtn.Visibility = item.Kind == ShelfItemKind.WebLink ? Visibility.Visible : Visibility.Collapsed;
            PathText.Text = item.Kind == ShelfItemKind.WebLink ? (item.LinkUrl ?? string.Empty) : "Smart content card";

            if (item.Kind == ShelfItemKind.ColorSwatch && item.ColorInfo is { } color)
            {
                MetadataText.Text = $"Color Swatch • RGB({color.R}, {color.G}, {color.B})";
                TextPreviewBlock.Text = $"Hex:  {color.Hex}\nRGB:  rgb({color.R}, {color.G}, {color.B})";
                TextPreviewScroller.Visibility = Visibility.Visible;
            }
            else
            {
                MetadataText.Text = item.Kind == ShelfItemKind.WebLink
                    ? "Web Link"
                    : $"Text • {(item.TextContent?.Length ?? 0)} characters";
                TextPreviewBlock.Text = item.TextContent ?? string.Empty;
                TextPreviewScroller.Visibility = Visibility.Visible;
            }
        }
        else if (item.IsStack)
        {
            MetadataText.Text = $"Stack • {item.LeafCount} items • {ByteSizeFormatter.Format(item.TotalSizeBytes)}";
            PathText.Text = "Multiple staged files";
            RevealBtn.Visibility = Visibility.Collapsed;
            OpenBtn.Visibility = Visibility.Collapsed;

            StackItemsList.ItemsSource = item.FlattenLeaves()
                .Select(l => $"• {l.DisplayName}  ({(l.Kind == ShelfItemKind.Directory ? "Folder" : ByteSizeFormatter.Format(l.SizeBytes))})")
                .ToList();
            StackPreviewScroller.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrWhiteSpace(item.FilePath))
        {
            string path = item.FilePath;
            PathText.Text = path;
            RevealBtn.Visibility = Visibility.Visible;
            OpenBtn.Visibility = Visibility.Visible;

            if (item.Kind == ShelfItemKind.Directory)
            {
                var entries = ReadDirectoryPreview(path, out int totalCount);
                MetadataText.Text = $"Folder • {totalCount} item{(totalCount == 1 ? "" : "s")} • Modified {GetModifiedText(path)}";
                if (entries.Count > 0)
                {
                    StackItemsList.ItemsSource = entries;
                    StackPreviewScroller.Visibility = Visibility.Visible;
                }
                else
                {
                    await LoadThumbnailPreviewAsync(path);
                }
            }
            else
            {
                string ext = Path.GetExtension(path);
                string extTag = string.IsNullOrEmpty(ext) ? "File" : ext.TrimStart('.').ToUpperInvariant();
                MetadataText.Text = $"{extTag} • {ByteSizeFormatter.Format(item.SizeBytes)} • Modified {GetModifiedText(path)}";

                if (PdfThumbnailProvider.IsPdfPath(path))
                {
                    var (pdfImg, pages) = await PdfThumbnailProvider.RenderFirstPageAsync(path, targetWidth: 520);
                    if (pdfImg is not null)
                    {
                        PreviewImage.Source = pdfImg;
                        PreviewImage.Visibility = Visibility.Visible;
                        MetadataText.Text = $"PDF • {pages} page{(pages == 1 ? "" : "s")} • {ByteSizeFormatter.Format(item.SizeBytes)}";
                    }
                    else
                    {
                        await LoadThumbnailPreviewAsync(path);
                    }
                }
                else if (ImageExtensions.Contains(ext))
                {
                    OcrBtn.Visibility = Visibility.Visible;
                    if (TryLoadImagePreview(path, out var bmp, out int origW, out int origH))
                    {
                        PreviewImage.Source = bmp;
                        PreviewImage.Visibility = Visibility.Visible;
                        if (origW > 0 && origH > 0)
                        {
                            MetadataText.Text = $"{extTag} • {origW} × {origH} px • {ByteSizeFormatter.Format(item.SizeBytes)}";
                        }
                    }
                    else
                    {
                        await LoadThumbnailPreviewAsync(path);
                    }
                }
                else if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var zipEntries = ReadZipPreview(path, out int totalZipEntries);
                    MetadataText.Text = $"ZIP Archive • {totalZipEntries} entr{(totalZipEntries == 1 ? "y" : "ies")} • {ByteSizeFormatter.Format(item.SizeBytes)}";
                    if (zipEntries.Count > 0)
                    {
                        StackItemsList.ItemsSource = zipEntries;
                        StackPreviewScroller.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        await LoadThumbnailPreviewAsync(path);
                    }
                }
                else if (TextExtensions.Contains(ext) || IsLikelyPlainTextFile(path))
                {
                    TextPreviewBlock.Text = ReadTextSnippet(path);
                    TextPreviewScroller.Visibility = Visibility.Visible;
                }
                else
                {
                    await LoadThumbnailPreviewAsync(path);
                }
            }
        }

        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        PositionBesideAnchor(anchorWindow, edge);
        Activate();
    }

    private void PositionBesideAnchor(Window anchor, DockEdge edge)
    {
        FloatingWindowHelper.PositionBesideWindow(this, anchor, edge, gapDip: 12.0);
    }

    private async Task LoadThumbnailPreviewAsync(string path)
    {
        var thumb = await ShellThumbnailProvider.GetThumbnailAsync(path, pixelSize: 320, thumbnailOnlyFirst: true);
        if (thumb is not null)
        {
            PreviewImage.Source = thumb;
            PreviewImage.Visibility = Visibility.Visible;
        }
        else
        {
            var icon = FileIconService.GetIcon(path, Directory.Exists(path));
            if (icon is not null)
            {
                PreviewImage.Source = icon;
                PreviewImage.Visibility = Visibility.Visible;
            }
        }
    }

    private static List<string> ReadDirectoryPreview(string folderPath, out int totalCount)
    {
        totalCount = 0;
        var list = new List<string>();
        try
        {
            var all = Directory.EnumerateFileSystemEntries(folderPath).ToList();
            totalCount = all.Count;
            foreach (var entry in all.Take(40))
            {
                bool isDir = Directory.Exists(entry);
                string name = Path.GetFileName(entry);
                string detail = isDir ? "Folder" : ByteSizeFormatter.Format(new FileInfo(entry).Length);
                list.Add($"• {name}  ({detail})");
            }

            if (totalCount > 40)
            {
                list.Add($"... and {totalCount - 40} more item(s)");
            }
        }
        catch
        {
        }

        return list;
    }

    private static List<string> ReadZipPreview(string zipPath, out int totalEntries)
    {
        totalEntries = 0;
        var list = new List<string>();
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            totalEntries = archive.Entries.Count;
            foreach (var entry in archive.Entries.Take(40))
            {
                list.Add($"• {entry.FullName}  ({ByteSizeFormatter.Format(entry.Length)})");
            }

            if (totalEntries > 40)
            {
                list.Add($"... and {totalEntries - 40} more entries");
            }
        }
        catch
        {
        }

        return list;
    }

    private static bool IsLikelyPlainTextFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > 2 * 1024 * 1024)
            {
                return false;
            }

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] sample = new byte[Math.Min(1024, (int)info.Length)];
            int read = fs.Read(sample, 0, sample.Length);
            if (read == 0)
            {
                return false;
            }

            int controlCount = 0;
            for (int i = 0; i < read; i++)
            {
                byte b = sample[i];
                if (b == 0)
                {
                    return false; // NUL byte => binary file
                }

                if (b < 32 && b is not (byte)'\t' and not (byte)'\n' and not (byte)'\r')
                {
                    controlCount++;
                }
            }

            return (double)controlCount / read < 0.05;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryLoadImagePreview(string path, out BitmapSource? bitmap, out int origWidth, out int origHeight)
    {
        bitmap = null;
        origWidth = 0;
        origHeight = 0;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count > 0)
            {
                origWidth = decoder.Frames[0].PixelWidth;
                origHeight = decoder.Frames[0].PixelHeight;
            }

            fs.Position = 0;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = Math.Min(680, Math.Max(1, origWidth));
            img.StreamSource = fs;
            img.EndInit();
            img.Freeze();

            bitmap = img;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadTextSnippet(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int toRead = (int)Math.Min(fs.Length, MaxTextPreviewBytes);
            var buffer = new byte[toRead];
            int read = fs.Read(buffer, 0, toRead);
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            if (fs.Length > MaxTextPreviewBytes)
            {
                text += "\n\n… (preview truncated at 32 KB)";
            }

            return text;
        }
        catch (Exception ex)
        {
            return $"Unable to preview file: {ex.Message}";
        }
    }

    private static string GetModifiedText(string path)
    {
        try
        {
            var dt = Directory.Exists(path) ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path);
            return dt.ToString("g");
        }
        catch
        {
            return "Unknown";
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Space)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Hide();

    private void OcrBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentItem?.FilePath is { } path && File.Exists(path))
        {
            OcrImageRequested?.Invoke(this, path);
        }
    }

    private void OpenBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentItem is null)
        {
            return;
        }

        if (_currentItem.Kind == ShelfItemKind.WebLink)
        {
            if (!string.IsNullOrWhiteSpace(_currentItem.LinkUrl)
                && Uri.TryCreate(_currentItem.LinkUrl.Trim(), UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
                catch
                {
                }
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(_currentItem.FilePath)
            && (File.Exists(_currentItem.FilePath) || Directory.Exists(_currentItem.FilePath)))
        {
            try
            {
                Process.Start(new ProcessStartInfo(_currentItem.FilePath) { UseShellExecute = true });
            }
            catch
            {
            }
        }
    }

    private void RevealBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentItem?.FilePath is { } path
            && !path.Contains('"')
            && (File.Exists(path) || Directory.Exists(path)))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            }
            catch
            {
            }
        }
    }
}
