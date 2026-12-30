using DropPad.Core.Models;

namespace DropPad.Core.Services;

public sealed record RestoreResult(int RestoredCount, int MissingCount);

public sealed class ShelfStore
{
    public const int MaxHistoryEntries = 20;

    private readonly List<ShelfItem> _items = new();
    private readonly List<HistoryEntry> _history = new();
    private readonly StagingManager _staging;

    public ShelfStore(StagingManager staging)
    {
        _staging = staging;
    }

    public IReadOnlyList<ShelfItem> Items => _items;
    public IReadOnlyList<HistoryEntry> History => _history;
    public StagingManager Staging => _staging;

    public bool IsEmpty => _items.Count == 0;
    public bool HasStackedItems => _items.Any(i => i.IsStack);
    public bool HasPinnedItems => _items.Any(i => i.IsPinned);
    public int TotalLeafCount => _items.Sum(i => i.LeafCount);

    public IReadOnlyList<ShelfItem> GetPinnedItems() => _items.Where(i => i.IsPinned).ToList();

    public void LoadPinnedItems(IEnumerable<ShelfItem> pinnedItems)
    {
        var existingPaths = new HashSet<string>(
            _items.SelectMany(i => i.GetAllFilePaths()),
            StringComparer.OrdinalIgnoreCase);

        int inserted = 0;
        foreach (var raw in pinnedItems)
        {
            if (raw.IsStack)
            {
                continue;
            }

            var item = raw.IsPinned ? raw : raw.WithPinned(true);
            if (item.IsFileBased)
            {
                if (string.IsNullOrWhiteSpace(item.FilePath) || (!File.Exists(item.FilePath) && !Directory.Exists(item.FilePath)))
                {
                    continue;
                }

                if (!existingPaths.Add(Path.GetFullPath(item.FilePath)))
                {
                    continue;
                }
            }
            else if (_items.Any(i => i.Kind == item.Kind && string.Equals(i.TextContent, item.TextContent, StringComparison.Ordinal)))
            {
                continue;
            }

            _items.Insert(inserted++, item);
        }

        if (inserted > 0)
        {
            NotifyChanged();
        }
    }

    public bool? TogglePin(Guid id, Func<ShelfItem, ShelfItem>? prepareForPin = null)
    {
        int index = _items.FindIndex(i => i.Id == id);
        if (index < 0 || _items[index].IsStack)
        {
            return null;
        }

        var current = _items[index];
        bool newPinned = !current.IsPinned;
        var updated = newPinned
            ? (prepareForPin is not null ? prepareForPin(current) : current.WithPinned(true))
            : current.WithPinned(false);

        _items[index] = updated;
        ReorderPinnedToTop();
        CleanupUnreferencedStaging();
        NotifyChanged();
        return newPinned;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<ShelfItem> AddPaths(
        IEnumerable<string> paths,
        OwnershipKind ownership = OwnershipKind.ExternalOriginal)
    {
        var existingPaths = new HashSet<string>(
            _items.SelectMany(i => i.GetAllFilePaths()),
            StringComparer.OrdinalIgnoreCase);

        var added = new List<ShelfItem>();

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch
            {
                continue;
            }

            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                continue;
            }

            if (!existingPaths.Add(fullPath))
            {
                continue;
            }

            var effectiveOwnership = ownership == OwnershipKind.StagedGenerated && _staging.IsInsideStaging(fullPath)
                ? OwnershipKind.StagedGenerated
                : OwnershipKind.ExternalOriginal;

            var item = ShelfItem.FromPath(fullPath, effectiveOwnership);
            _items.Add(item);
            added.Add(item);
        }

        if (added.Count > 0)
        {
            NotifyChanged();
        }

        return added;
    }

    public ShelfItem? AddSmartText(string rawText)
    {
        var item = SmartContentParser.ParseText(rawText);
        if (item is null)
        {
            return null;
        }

        // Deduplicate identical smart content already on the shelf.
        if (_items.Any(i => i.Kind == item.Kind && string.Equals(i.TextContent, item.TextContent, StringComparison.Ordinal)))
        {
            return null;
        }

        _items.Add(item);
        NotifyChanged();
        return item;
    }

    public int RemoveItems(IEnumerable<Guid> ids, bool recordInHistory = true)
    {
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
        {
            return 0;
        }

        var toRemove = _items.Where(i => idSet.Contains(i.Id)).ToList();
        if (toRemove.Count == 0)
        {
            return 0;
        }

        foreach (var item in toRemove)
        {
            _items.Remove(item);
            if (recordInHistory)
            {
                PushHistory(item);
            }
        }

        CleanupUnreferencedStaging();
        NotifyChanged();
        return toRemove.Count;
    }

    /// <summary>
    /// Reconciles the shelf after external/batch file moves or Recycle Bin actions,
    /// removing matching leaf paths from both top-level cards and stacks.
    /// </summary>
    public int RemoveByPaths(IEnumerable<string> paths, bool recordInHistory = false)
    {
        var removeSet = new HashSet<string>(
            paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath),
            StringComparer.OrdinalIgnoreCase);

        if (removeSet.Count == 0 || _items.Count == 0)
        {
            return 0;
        }

        int removedLeaves = 0;
        var updated = new List<ShelfItem>(_items.Count);

        foreach (var item in _items)
        {
            if (!item.IsStack)
            {
                if (item.FilePath is not null && removeSet.Contains(Path.GetFullPath(item.FilePath)))
                {
                    removedLeaves++;
                    if (recordInHistory)
                    {
                        PushHistory(item);
                    }
                }
                else
                {
                    updated.Add(item);
                }
            }
            else
            {
                var remainingLeaves = new List<ShelfItem>();
                foreach (var leaf in item.FlattenLeaves())
                {
                    if (leaf.FilePath is not null && removeSet.Contains(Path.GetFullPath(leaf.FilePath)))
                    {
                        removedLeaves++;
                        if (recordInHistory)
                        {
                            PushHistory(leaf);
                        }
                    }
                    else
                    {
                        remainingLeaves.Add(leaf);
                    }
                }

                if (remainingLeaves.Count == 1)
                {
                    updated.Add(remainingLeaves[0]);
                }
                else if (remainingLeaves.Count > 1)
                {
                    updated.Add(ShelfItem.CreateStack(remainingLeaves));
                }
            }
        }

        if (removedLeaves > 0)
        {
            _items.Clear();
            _items.AddRange(updated);
            CleanupUnreferencedStaging();
            NotifyChanged();
        }

        return removedLeaves;
    }

    public int ClearAll(bool recordInHistory = true, bool includePinned = false)
    {
        var removable = includePinned
            ? _items.ToList()
            : _items.Where(i => !i.IsPinned).ToList();

        if (removable.Count == 0)
        {
            return 0;
        }

        if (recordInHistory)
        {
            // Preserve order so most recent appears first in drawer.
            foreach (var item in removable)
            {
                PushHistory(item);
            }
        }

        if (includePinned)
        {
            _items.Clear();
        }
        else
        {
            _items.RemoveAll(i => !i.IsPinned);
        }

        CleanupUnreferencedStaging();
        NotifyChanged();
        return removable.Count;
    }

    public bool StackAll()
    {
        var pinnedItems = _items.Where(i => i.IsPinned).ToList();
        var unpinnedFileItems = _items.Where(i => !i.IsPinned && i.IsFileBased).ToList();
        var allLeaves = unpinnedFileItems.SelectMany(i => i.FlattenLeaves()).ToList();
        if (allLeaves.Count < 2)
        {
            return false;
        }

        if (unpinnedFileItems.Count == 1 && unpinnedFileItems[0].IsStack)
        {
            return false;
        }

        var unpinnedSmartItems = _items.Where(i => !i.IsPinned && !i.IsFileBased).ToList();
        var stack = ShelfItem.CreateStack(allLeaves);
        _items.Clear();
        _items.AddRange(pinnedItems);
        _items.Add(stack);
        _items.AddRange(unpinnedSmartItems);
        NotifyChanged();
        return true;
    }

    public bool UnstackAll()
    {
        if (!HasStackedItems)
        {
            return false;
        }

        var expanded = _items.SelectMany(i => i.FlattenLeaves()).ToList();
        _items.Clear();
        _items.AddRange(expanded);
        NotifyChanged();
        return true;
    }

    public bool SplitStack(Guid stackId)
    {
        var index = _items.FindIndex(i => i.Id == stackId && i.IsStack);
        if (index < 0)
        {
            return false;
        }

        var stack = _items[index];
        var children = stack.FlattenLeaves().ToList();
        _items.RemoveAt(index);
        _items.InsertRange(index, children);
        NotifyChanged();
        return true;
    }

    public RestoreResult RestoreFromHistory(Guid historyId)
    {
        var index = _history.FindIndex(h => h.Id == historyId);
        if (index < 0)
        {
            return new RestoreResult(0, 0);
        }

        var entry = _history[index];
        _history.RemoveAt(index);

        var result = RestoreItem(entry.Item);
        CleanupUnreferencedStaging();
        NotifyChanged();
        return result;
    }

    public RestoreResult RestoreAllHistory()
    {
        if (_history.Count == 0)
        {
            return new RestoreResult(0, 0);
        }

        var snapshot = _history.ToList();
        _history.Clear();

        int restored = 0;
        int missing = 0;

        foreach (var entry in snapshot)
        {
            var r = RestoreItem(entry.Item);
            restored += r.RestoredCount;
            missing += r.MissingCount;
        }

        CleanupUnreferencedStaging();
        NotifyChanged();
        return new RestoreResult(restored, missing);
    }

    public void ClearHistory()
    {
        if (_history.Count == 0)
        {
            return;
        }

        _history.Clear();
        CleanupUnreferencedStaging();
        NotifyChanged();
    }

    public IReadOnlyList<string> GetAllReferencedStagedPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in _items)
        {
            foreach (var p in item.GetStagedFilePaths())
            {
                paths.Add(p);
            }
        }

        foreach (var entry in _history)
        {
            foreach (var p in entry.Item.GetStagedFilePaths())
            {
                paths.Add(p);
            }
        }

        return paths.ToList();
    }

    private RestoreResult RestoreItem(ShelfItem item)
    {
        if (item.IsSmartContent)
        {
            if (!_items.Any(i => i.Kind == item.Kind && string.Equals(i.TextContent, item.TextContent, StringComparison.Ordinal)))
            {
                _items.Add(item);
                return new RestoreResult(1, 0);
            }

            return new RestoreResult(0, 0);
        }

        var existingPaths = new HashSet<string>(
            _items.SelectMany(i => i.GetAllFilePaths()),
            StringComparer.OrdinalIgnoreCase);

        var leaves = item.FlattenLeaves().ToList();
        var validLeaves = new List<ShelfItem>();
        int missing = 0;

        foreach (var leaf in leaves)
        {
            if (string.IsNullOrWhiteSpace(leaf.FilePath) || (!File.Exists(leaf.FilePath) && !Directory.Exists(leaf.FilePath)))
            {
                missing++;
                continue;
            }

            if (existingPaths.Add(leaf.FilePath))
            {
                validLeaves.Add(leaf);
            }
        }

        if (validLeaves.Count == 0)
        {
            return new RestoreResult(0, missing);
        }

        if (item.IsStack && validLeaves.Count > 1)
        {
            _items.Add(ShelfItem.CreateStack(validLeaves));
        }
        else
        {
            _items.AddRange(validLeaves);
        }

        return new RestoreResult(validLeaves.Count, missing);
    }

    private void PushHistory(ShelfItem item)
    {
        _history.Insert(0, new HistoryEntry
        {
            Item = item,
            RemovedAtUtc = DateTimeOffset.UtcNow
        });

        while (_history.Count > MaxHistoryEntries)
        {
            _history.RemoveAt(_history.Count - 1);
        }
    }

    private void CleanupUnreferencedStaging()
    {
        _staging.CleanupUnreferenced(GetAllReferencedStagedPaths());
    }

    private void ReorderPinnedToTop()
    {
        var pinned = _items.Where(i => i.IsPinned).ToList();
        var unpinned = _items.Where(i => !i.IsPinned).ToList();
        _items.Clear();
        _items.AddRange(pinned);
        _items.AddRange(unpinned);
    }

    private void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
