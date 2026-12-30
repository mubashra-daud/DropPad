namespace DropShelf.Core.Models;

public sealed record ColorSwatchInfo(string Hex, byte R, byte G, byte B);

public sealed class ShelfItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ShelfItemKind Kind { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? FilePath { get; init; }
    public string? TextContent { get; init; }
    public string? LinkUrl { get; init; }
    public ColorSwatchInfo? ColorInfo { get; init; }
    public long SizeBytes { get; init; }
    public OwnershipKind Ownership { get; init; } = OwnershipKind.ExternalOriginal;
    public bool IsPinned { get; init; }
    public DateTimeOffset AddedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<ShelfItem> Children { get; init; } = Array.Empty<ShelfItem>();

    public bool IsStack => Kind == ShelfItemKind.Stack;
    public bool IsFileBased => Kind is ShelfItemKind.File or ShelfItemKind.Directory or ShelfItemKind.Stack;
    public bool IsSmartContent => Kind is ShelfItemKind.ColorSwatch or ShelfItemKind.WebLink or ShelfItemKind.TextSnippet;

    public int LeafCount => IsStack ? Children.Sum(c => c.LeafCount) : 1;

    public long TotalSizeBytes => IsStack ? Children.Sum(c => c.TotalSizeBytes) : SizeBytes;

    public IEnumerable<ShelfItem> FlattenLeaves()
    {
        if (!IsStack)
        {
            yield return this;
            yield break;
        }

        foreach (var child in Children)
        {
            foreach (var leaf in child.FlattenLeaves())
            {
                yield return leaf;
            }
        }
    }

    public IReadOnlyList<string> GetAllFilePaths() =>
        FlattenLeaves()
            .Where(leaf => !string.IsNullOrWhiteSpace(leaf.FilePath))
            .Select(leaf => leaf.FilePath!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IEnumerable<string> GetStagedFilePaths() =>
        FlattenLeaves()
            .Where(leaf => leaf.Ownership == OwnershipKind.StagedGenerated && !string.IsNullOrWhiteSpace(leaf.FilePath))
            .Select(leaf => leaf.FilePath!);

    public ShelfItem WithPinned(bool isPinned, string? overrideFilePath = null, OwnershipKind? overrideOwnership = null) => new()
    {
        Id = Id,
        Kind = Kind,
        DisplayName = DisplayName,
        FilePath = overrideFilePath ?? FilePath,
        TextContent = TextContent,
        LinkUrl = LinkUrl,
        ColorInfo = ColorInfo,
        SizeBytes = SizeBytes,
        Ownership = overrideOwnership ?? Ownership,
        IsPinned = isPinned,
        AddedAtUtc = AddedAtUtc,
        Children = Children
    };

    public static ShelfItem FromPath(string path, OwnershipKind ownership = OwnershipKind.ExternalOriginal)
    {
        var fullPath = Path.GetFullPath(path);
        var isDirectory = Directory.Exists(fullPath);
        long size = 0;

        if (!isDirectory && File.Exists(fullPath))
        {
            try
            {
                size = new FileInfo(fullPath).Length;
            }
            catch
            {
                size = 0;
            }
        }

        var trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = fullPath;
        }

        return new ShelfItem
        {
            Kind = isDirectory ? ShelfItemKind.Directory : ShelfItemKind.File,
            DisplayName = name,
            FilePath = fullPath,
            SizeBytes = size,
            Ownership = ownership,
            AddedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public static ShelfItem CreateColorSwatch(ColorSwatchInfo color) => new()
    {
        Kind = ShelfItemKind.ColorSwatch,
        DisplayName = color.Hex,
        TextContent = color.Hex,
        ColorInfo = color,
        Ownership = OwnershipKind.ExternalOriginal,
        AddedAtUtc = DateTimeOffset.UtcNow
    };

    public static ShelfItem CreateWebLink(string url, string host) => new()
    {
        Kind = ShelfItemKind.WebLink,
        DisplayName = host,
        LinkUrl = url,
        TextContent = url,
        Ownership = OwnershipKind.ExternalOriginal,
        AddedAtUtc = DateTimeOffset.UtcNow
    };

    public static ShelfItem CreateTextSnippet(string exactText)
    {
        var singleLine = exactText.Trim().Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        var preview = singleLine.Length > 72 ? singleLine[..72] + "…" : singleLine;
        return new ShelfItem
        {
            Kind = ShelfItemKind.TextSnippet,
            DisplayName = string.IsNullOrWhiteSpace(preview) ? "(Whitespace snippet)" : preview,
            TextContent = exactText,
            SizeBytes = System.Text.Encoding.UTF8.GetByteCount(exactText),
            Ownership = OwnershipKind.ExternalOriginal,
            AddedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public static ShelfItem CreateStack(IEnumerable<ShelfItem> items, string? label = null)
    {
        var leaves = items.SelectMany(i => i.FlattenLeaves()).ToList();
        return new ShelfItem
        {
            Kind = ShelfItemKind.Stack,
            DisplayName = label ?? $"Stack ({leaves.Count} items)",
            Ownership = leaves.All(l => l.Ownership == OwnershipKind.StagedGenerated)
                ? OwnershipKind.StagedGenerated
                : OwnershipKind.ExternalOriginal,
            Children = leaves,
            AddedAtUtc = DateTimeOffset.UtcNow
        };
    }
}
