using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using DropPad.Core.Models;
using DropPad.Core.Services;
using DropPad.Media;
using DropPad.Platform.Windows;

namespace DropPad.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

public sealed class ShelfItemViewModel : ObservableObject
{
    private bool _isSelected;
    private ImageSource? _icon;
    private bool _hasRichPreview;

    public ShelfItemViewModel(ShelfItem model)
    {
        Model = model;
        if (model.IsFileBased)
        {
            _icon = ResolveFastIcon(model);
            LoadRichThumbnailAsync(model);
        }

        if (model.ColorInfo is { } c)
        {
            var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            brush.Freeze();
            SwatchBrush = brush;
        }
    }

    public ShelfItem Model { get; }
    public Guid Id => Model.Id;
    public string DisplayName => Model.DisplayName;
    public bool IsStack => Model.IsStack;
    public bool IsFileBased => Model.IsFileBased;
    public bool IsColorSwatch => Model.Kind == ShelfItemKind.ColorSwatch;
    public bool IsWebLink => Model.Kind == ShelfItemKind.WebLink;
    public bool IsTextSnippet => Model.Kind == ShelfItemKind.TextSnippet;
    public bool IsSmartContent => Model.IsSmartContent;
    public bool IsStaged => Model.Ownership == OwnershipKind.StagedGenerated;
    public bool IsPinned => Model.IsPinned;
    public bool CanPin => !Model.IsStack;
    public string PinGlyph => Model.IsPinned ? "\uE840" : "\uE718";
    public string PinTooltip => Model.IsPinned ? "Unpin item" : "Pin item (survives Clear & restart)";
    public bool IsImageFile => Model.Kind == ShelfItemKind.File
        && !string.IsNullOrWhiteSpace(Model.FilePath)
        && ImageProcessingService.SupportedInputExtensions.Contains(Path.GetExtension(Model.FilePath));
    public Brush? SwatchBrush { get; }

    public string SmartGlyph => Model.Kind switch
    {
        ShelfItemKind.WebLink => "\uE774",
        ShelfItemKind.TextSnippet => "\uE8A5",
        _ => string.Empty
    };

    public ImageSource? Icon
    {
        get => _icon;
        private set => SetProperty(ref _icon, value);
    }

    public bool HasRichPreview
    {
        get => _hasRichPreview;
        private set => SetProperty(ref _hasRichPreview, value);
    }

    public string FileTypeTag
    {
        get
        {
            if (Model.Kind == ShelfItemKind.Directory)
            {
                return "FOLDER";
            }

            if (Model.IsStack)
            {
                return "STACK";
            }

            if (!string.IsNullOrWhiteSpace(Model.FilePath))
            {
                string ext = Path.GetExtension(Model.FilePath).TrimStart('.').ToUpperInvariant();
                if (!string.IsNullOrEmpty(ext))
                {
                    return ext.Length > 6 ? ext[..6] : ext;
                }
            }

            return string.Empty;
        }
    }

    public string Subtitle
    {
        get
        {
            if (Model.Kind == ShelfItemKind.ColorSwatch && Model.ColorInfo is { } c)
            {
                return $"RGB({c.R}, {c.G}, {c.B})";
            }

            if (Model.Kind == ShelfItemKind.WebLink)
            {
                return Model.LinkUrl ?? "Web link";
            }

            if (Model.Kind == ShelfItemKind.TextSnippet)
            {
                int chars = Model.TextContent?.Length ?? 0;
                return $"Text snippet • {chars} char{(chars == 1 ? "" : "s")}";
            }

            if (Model.IsStack)
            {
                var sizeText = Model.TotalSizeBytes > 0
                    ? $" • {ByteSizeFormatter.Format(Model.TotalSizeBytes)}"
                    : string.Empty;
                return $"{Model.LeafCount} items{sizeText}";
            }

            if (Model.Kind == ShelfItemKind.Directory)
            {
                return "Folder";
            }

            string ext = !string.IsNullOrWhiteSpace(Model.FilePath)
                ? Path.GetExtension(Model.FilePath).TrimStart('.').ToUpperInvariant()
                : string.Empty;
            string size = ByteSizeFormatter.Format(Model.SizeBytes);
            return string.IsNullOrEmpty(ext) ? size : $"{size} • {ext}";
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    private static ImageSource? ResolveFastIcon(ShelfItem item)
    {
        var leaf = item.FlattenLeaves().FirstOrDefault();
        if (leaf is null || string.IsNullOrWhiteSpace(leaf.FilePath))
        {
            return null;
        }

        return FileIconService.GetIcon(leaf.FilePath, leaf.Kind == ShelfItemKind.Directory);
    }

    private void LoadRichThumbnailAsync(ShelfItem item)
    {
        var leaf = item.FlattenLeaves().FirstOrDefault();
        if (leaf is null || string.IsNullOrWhiteSpace(leaf.FilePath) || leaf.Kind == ShelfItemKind.Directory)
        {
            return;
        }

        var path = leaf.FilePath;
        _ = Task.Run(async () =>
        {
            ImageSource? preview = null;

            // 1. Live Page-1 preview for PDFs via Windows 11 built-in WinRT PdfDocument
            if (PdfThumbnailProvider.IsPdfPath(path))
            {
                var (pdfImg, _) = await PdfThumbnailProvider.RenderFirstPageAsync(path, targetWidth: 160);
                preview = pdfImg;
            }

            // 2. Direct WIC/WPF thumbnail for all image formats (PNG, JPG, WebP, AVIF, HEIC, GIF, ICO, TIFF, BMP)
            if (preview is null && ImageProcessingService.SupportedInputExtensions.Contains(Path.GetExtension(path)))
            {
                preview = TryDecodeImageThumbnail(path, decodeWidth: 128);
            }

            // 3. Windows Shell thumbnail provider for videos (MP4/MKV/MOV), Office docs (DOCX/PPTX/XLSX), SVG, and all registered formats
            if (preview is null)
            {
                preview = await ShellThumbnailProvider.GetThumbnailAsync(path, pixelSize: 128, thumbnailOnlyFirst: true);
            }

            if (preview is not null && Application.Current is { Dispatcher: { } dispatcher })
            {
                _ = dispatcher.BeginInvoke(() =>
                {
                    Icon = preview;
                    HasRichPreview = true;
                });
            }
        });
    }

    private static ImageSource? TryDecodeImageThumbnail(string path, int decodeWidth)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = decodeWidth;
            img.StreamSource = fs;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }
}

public sealed class HistoryEntryViewModel
{
    public HistoryEntryViewModel(HistoryEntry entry)
    {
        Entry = entry;
        var leaf = entry.Item.FlattenLeaves().FirstOrDefault();
        Icon = leaf?.FilePath is not null
            ? FileIconService.GetIcon(leaf.FilePath, leaf.Kind == ShelfItemKind.Directory)
            : null;
    }

    public HistoryEntry Entry { get; }
    public Guid Id => Entry.Id;
    public string DisplayName => Entry.Item.DisplayName;
    public string Subtitle => Entry.Item.IsStack
        ? $"Stack ({Entry.Item.LeafCount} items)"
        : Entry.Item.IsSmartContent
            ? Entry.Item.Kind.ToString()
            : Entry.Item.Kind == ShelfItemKind.Directory
                ? "Folder"
                : ByteSizeFormatter.Format(Entry.Item.SizeBytes);
    public ImageSource? Icon { get; }
}

public sealed class ClipboardEntryViewModel
{
    public ClipboardEntryViewModel(ClipboardEntry entry)
    {
        Entry = entry;
    }

    public ClipboardEntry Entry { get; }
    public Guid Id => Entry.Id;
    public string PreviewText => Entry.PreviewText;
    public string ExactText => Entry.ExactText;
    public bool IsPinned => Entry.IsPinned;
    public string PinGlyph => Entry.IsPinned ? "\uE840" : "\uE718";
    public string Subtitle
    {
        get
        {
            var remaining = Entry.ExpiresAtUtc - DateTimeOffset.UtcNow;
            string exp = remaining.TotalMinutes < 1
                ? "<1m left"
                : remaining.TotalHours >= 1
                    ? $"{(int)Math.Ceiling(remaining.TotalHours)}h left"
                    : $"{(int)Math.Ceiling(remaining.TotalMinutes)}m left";
            return $"{ByteSizeFormatter.Format(Entry.ByteCount)} • {exp}";
        }
    }
}
