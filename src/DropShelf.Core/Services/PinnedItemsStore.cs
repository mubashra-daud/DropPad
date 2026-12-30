using System.Text.Json;
using DropShelf.Core.Models;

namespace DropShelf.Core.Services;

/// <summary>
/// Persists pinned shelf items across Clear and app restarts.
/// Any pinned staged/generated file is copied into a durable Pinned folder so staging cleanup never deletes it.
/// </summary>
public sealed class PinnedItemsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _indexPath;
    private readonly string _pinnedFilesDir;

    public PinnedItemsStore(string? baseDirectory = null)
    {
        var root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DropPad");
        Directory.CreateDirectory(root);

        _indexPath = Path.Combine(root, "pinned.json");
        _pinnedFilesDir = Path.Combine(root, "Pinned");
    }

    public string PinnedFilesDirectory => _pinnedFilesDir;

    /// <summary>
    /// Ensures a pinned item is backed by a durable file path (copying staged/temporary files into Pinned\).
    /// </summary>
    public ShelfItem PrepareForPin(ShelfItem item)
    {
        if (item.Ownership == OwnershipKind.StagedGenerated
            && !string.IsNullOrWhiteSpace(item.FilePath)
            && File.Exists(item.FilePath))
        {
            Directory.CreateDirectory(_pinnedFilesDir);
            string fileName = Path.GetFileName(item.FilePath);
            string destPath = FileRoutingService.ResolveUniqueTargetPath(_pinnedFilesDir, fileName, isDirectory: false);
            File.Copy(item.FilePath, destPath, overwrite: false);
            return item.WithPinned(true, overrideFilePath: destPath, overrideOwnership: OwnershipKind.ExternalOriginal);
        }

        return item.WithPinned(true);
    }

    public IReadOnlyList<ShelfItem> Load()
    {
        if (!File.Exists(_indexPath))
        {
            return Array.Empty<ShelfItem>();
        }

        try
        {
            string json = File.ReadAllText(_indexPath);
            var records = JsonSerializer.Deserialize<List<PinnedItemRecord>>(json, JsonOptions);
            if (records is null || records.Count == 0)
            {
                return Array.Empty<ShelfItem>();
            }

            var items = new List<ShelfItem>();
            foreach (var rec in records)
            {
                if (rec.Kind is ShelfItemKind.File or ShelfItemKind.Directory)
                {
                    if (string.IsNullOrWhiteSpace(rec.FilePath) || (!File.Exists(rec.FilePath) && !Directory.Exists(rec.FilePath)))
                    {
                        continue;
                    }

                    var item = ShelfItem.FromPath(rec.FilePath, OwnershipKind.ExternalOriginal).WithPinned(true);
                    items.Add(item);
                }
                else if (rec.Kind == ShelfItemKind.ColorSwatch && !string.IsNullOrWhiteSpace(rec.TextContent))
                {
                    if (SmartContentParser.ParseText(rec.TextContent) is { } colorItem)
                    {
                        items.Add(colorItem.WithPinned(true));
                    }
                }
                else if (rec.Kind == ShelfItemKind.WebLink && !string.IsNullOrWhiteSpace(rec.LinkUrl))
                {
                    if (SmartContentParser.ParseText(rec.LinkUrl) is { } linkItem)
                    {
                        items.Add(linkItem.WithPinned(true));
                    }
                }
                else if (rec.Kind == ShelfItemKind.TextSnippet && !string.IsNullOrEmpty(rec.TextContent))
                {
                    items.Add(ShelfItem.CreateTextSnippet(rec.TextContent).WithPinned(true));
                }
            }

            return items;
        }
        catch
        {
            return Array.Empty<ShelfItem>();
        }
    }

    public void Save(IEnumerable<ShelfItem> pinnedItems)
    {
        var list = pinnedItems
            .Where(i => i.IsPinned && !i.IsStack)
            .Select(i => new PinnedItemRecord
            {
                Kind = i.Kind,
                FilePath = i.FilePath,
                TextContent = i.TextContent,
                LinkUrl = i.LinkUrl
            })
            .ToList();

        try
        {
            string tempPath = _indexPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(list, JsonOptions));
            File.Move(tempPath, _indexPath, overwrite: true);
        }
        catch
        {
            // Ignore transient IO failures.
        }

        CleanupUnreferencedPinnedFiles(list);
    }

    private void CleanupUnreferencedPinnedFiles(List<PinnedItemRecord> activeRecords)
    {
        if (!Directory.Exists(_pinnedFilesDir))
        {
            return;
        }

        var referenced = new HashSet<string>(
            activeRecords
                .Where(r => !string.IsNullOrWhiteSpace(r.FilePath))
                .Select(r => Path.GetFullPath(r.FilePath!)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(_pinnedFilesDir))
        {
            string full = Path.GetFullPath(file);
            if (!referenced.Contains(full))
            {
                try
                {
                    File.Delete(full);
                }
                catch
                {
                }
            }
        }
    }

    private sealed class PinnedItemRecord
    {
        public ShelfItemKind Kind { get; set; }
        public string? FilePath { get; set; }
        public string? TextContent { get; set; }
        public string? LinkUrl { get; set; }
    }
}
