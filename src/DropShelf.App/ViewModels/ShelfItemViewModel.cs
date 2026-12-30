using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using DropShelf.Core.Models;
using DropShelf.Core.Services;
using DropShelf.Media;
using DropShelf.Platform.Windows;

namespace DropShelf.App.ViewModels;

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

            return ByteSizeFormatter.Format(Model.SizeBytes);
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
            var thumb = await ShellThumbnailProvider.GetThumbnailAsync(path, pixelSize: 128, thumbnailOnlyFirst: true);
            if (thumb is not null && Application.Current is { Dispatcher: { } dispatcher })
            {
                _ = dispatcher.BeginInvoke(() => Icon = thumb);
            }
        });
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
