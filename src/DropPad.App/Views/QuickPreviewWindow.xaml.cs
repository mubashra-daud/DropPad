using System.Diagnostics;
using System.IO;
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
        ".png", ".jpg", ".jpeg", ".jfif", ".jpe", ".bmp", ".gif", ".webp", ".ico", ".tif", ".tiff", ".avif", ".heic", ".heif"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".json", ".xml", ".yaml", ".yml", ".csv", ".log", ".ini", ".toml",
        ".cs", ".xaml", ".csproj", ".sln", ".py", ".js", ".ts", ".jsx", ".tsx", ".html",
        ".css", ".scss", ".ps1", ".sh", ".bat", ".cmd", ".sql", ".swift", ".c", ".cpp",
        ".h", ".hpp", ".rs", ".go", ".java", ".kt", ".rb", ".php", ".gitignore", ".env"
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
                MetadataText.Text = $"Folder • Modified {GetModifiedText(path)}";
                await LoadThumbnailPreviewAsync(path);
            }
            else
            {
                string ext = Path.GetExtension(path);
                MetadataText.Text = $"{ByteSizeFormatter.Format(item.SizeBytes)} • Modified {GetModifiedText(path)}";

                if (ImageExtensions.Contains(ext))
                {
                    OcrBtn.Visibility = Visibility.Visible;
                    if (TryLoadImagePreview(path, out var bmp, out int origW, out int origH))
                    {
                        PreviewImage.Source = bmp;
                        PreviewImage.Visibility = Visibility.Visible;
                        if (origW > 0 && origH > 0)
                        {
                            MetadataText.Text = $"{origW} × {origH} px • {ByteSizeFormatter.Format(item.SizeBytes)}";
                        }
                    }
                    else
                    {
                        await LoadThumbnailPreviewAsync(path);
                    }
                }
                else if (TextExtensions.Contains(ext))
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
        var thumb = await ShellThumbnailProvider.GetThumbnailAsync(path, pixelSize: 256, thumbnailOnlyFirst: true);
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
