using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using DropPad.Core.Models;
using DropPad.Core.Services;
using DropPad.Media;
using DropPad.Platform.Windows;

namespace DropPad.App.ViewModels;

public enum QuickActionKind
{
    Zip,
    CopyPath,
    Desktop,
    Downloads,
    Share,
    MediaTools,
    Images,
    Pdf,
    Compress,
    Trash
}

public sealed class MainShelfViewModel : ObservableObject
{
    private readonly ShelfStore _store;
    private readonly ClipboardStore _clipboardStore;
    private readonly PinnedItemsStore _pinnedStore;
    private readonly SettingsStore _settingsStore;
    private readonly OperationCoordinator _coordinator;
    private readonly ZipArchiveService _zipService;
    private readonly FileRoutingService _routingService;
    private readonly LosslessCompressionService _compressionService;
    private readonly DispatcherTimer _statusClearTimer;

    private AppSettings _settings;
    private bool _isHistoryOpen;
    private bool _isClipboardViewOpen;
    private bool _isDragOver;
    private bool _isPeeking;
    private Guid? _lastSelectedAnchorId;
    private string _statusMessage = string.Empty;

    private bool _isOperationRunning;
    private string _operationTitle = string.Empty;
    private string _operationDetail = string.Empty;
    private double _operationPercent;
    private bool _isOperationIndeterminate = true;

    public MainShelfViewModel(
        ShelfStore store,
        ClipboardStore clipboardStore,
        PinnedItemsStore pinnedStore,
        SettingsStore settingsStore,
        AppSettings settings,
        OperationCoordinator coordinator,
        ZipArchiveService zipService,
        FileRoutingService routingService,
        LosslessCompressionService compressionService)
    {
        _store = store;
        _clipboardStore = clipboardStore;
        _pinnedStore = pinnedStore;
        _settingsStore = settingsStore;
        _settings = settings;
        _coordinator = coordinator;
        _zipService = zipService;
        _routingService = routingService;
        _compressionService = compressionService;

        _statusClearTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _statusClearTimer.Tick += (_, _) =>
        {
            _statusClearTimer.Stop();
            StatusMessage = string.Empty;
        };

        _store.Changed += (_, _) => RunOnUi(SyncFromStore);
        _clipboardStore.Changed += (_, _) => RunOnUi(SyncClipboardEntries);

        _coordinator.RunningStateChanged += (_, running) => RunOnUi(() =>
        {
            IsOperationRunning = running;
            OnPropertyChanged(nameof(CanExecuteActions));
        });
        _coordinator.ProgressChanged += (_, p) => RunOnUi(() =>
        {
            if (p is null)
            {
                OperationTitle = string.Empty;
                OperationDetail = string.Empty;
                OperationPercent = 0;
                IsOperationIndeterminate = true;
            }
            else
            {
                OperationTitle = p.Title;
                OperationDetail = p.Detail;
                IsOperationIndeterminate = !p.Fraction.HasValue;
                OperationPercent = p.Fraction.HasValue ? Math.Clamp(p.Fraction.Value * 100.0, 0, 100) : 0;
            }
        });

        SyncFromStore();
        SyncClipboardEntries();
    }

    public ObservableCollection<ShelfItemViewModel> Items { get; } = new();
    public ObservableCollection<HistoryEntryViewModel> HistoryEntries { get; } = new();
    public ObservableCollection<ClipboardEntryViewModel> ClipboardEntries { get; } = new();

    public AppSettings Settings => _settings;

    public bool IsEmpty => Items.Count == 0;
    public bool HasItems => Items.Count > 0;
    public bool HasFileItems => Items.Any(i => i.IsFileBased);
    public bool HasStackedItems => _store.HasStackedItems;
    public bool HasPinnedItems => _store.HasPinnedItems;
    public bool CanStackOrUnstack => _store.HasStackedItems || _store.Items.Where(i => !i.IsPinned && i.IsFileBased).Sum(i => i.LeafCount) >= 2;
    public string StackButtonLabel => _store.HasStackedItems ? "Unstack" : "Stack";
    public int ItemBadgeCount => _store.TotalLeafCount;
    public string ItemCountCaption
    {
        get
        {
            int count = _store.TotalLeafCount;
            if (count == 0)
            {
                return "0 files";
            }

            bool allFiles = Items.Count > 0 && Items.All(i => i.IsFileBased);
            string noun = allFiles ? "file" : "item";
            return $"{count} {noun}{(count == 1 ? "" : "s")}";
        }
    }
    public string TransferModeLabel => _settings.TransferMode == TransferMode.Cut ? "Cut" : "Copy";

    public bool ShowActionGrid => _settings.ShowActionGrid;
    public bool AutoHideAfterDrop => _settings.AutoHideAfterDrop;
    public bool IsSidebarExpanded => _settings.SidebarExpanded;
    public bool CanExecuteActions => !IsOperationRunning;

    public bool IsClipboardViewOpen
    {
        get => _isClipboardViewOpen;
        set
        {
            if (SetProperty(ref _isClipboardViewOpen, value))
            {
                OnPropertyChanged(nameof(IsShelfViewVisible));
            }
        }
    }

    public bool IsShelfViewVisible => !_isClipboardViewOpen;
    public bool IsClipboardEnabled => _settings.ClipboardHistoryEnabled;
    public bool HasClipboardEntries => ClipboardEntries.Count > 0;
    public string ClipboardExpiryLabel => _settings.ClipboardExpiryMinutes switch
    {
        <= 5 => "5m expiry",
        <= 15 => "15m expiry",
        <= 60 => "1h expiry",
        <= 240 => "4h expiry",
        _ => "24h expiry"
    };

    public bool IsCopyMode
    {
        get => _settings.TransferMode == TransferMode.Copy;
        set { if (value) SetTransferMode(TransferMode.Copy); }
    }

    public bool IsCutMode
    {
        get => _settings.TransferMode == TransferMode.Cut;
        set { if (value) SetTransferMode(TransferMode.Cut); }
    }

    public bool IsHistoryOpen
    {
        get => _isHistoryOpen;
        set => SetProperty(ref _isHistoryOpen, value);
    }

    public bool HasHistory => HistoryEntries.Count > 0;

    public bool IsDragOver
    {
        get => _isDragOver;
        set => SetProperty(ref _isDragOver, value);
    }

    public bool IsPeeking
    {
        get => _isPeeking;
        set
        {
            if (SetProperty(ref _isPeeking, value))
            {
                OnPropertyChanged(nameof(CollapseFluentGlyph));
                OnPropertyChanged(nameof(CollapseTooltip));
            }
        }
    }

    public string CollapseFluentGlyph
    {
        get
        {
            if (IsPeeking)
            {
                return _settings.DockEdge == DockEdge.Right ? "\uE76B" : "\uE76C";
            }

            return _settings.DockEdge == DockEdge.Right ? "\uE76C" : "\uE76B";
        }
    }

    public string CollapseTooltip => IsPeeking ? "Lock shelf open" : "Collapse to edge tab";
    public string EdgeTabFluentGlyph => _settings.DockEdge == DockEdge.Right ? "\uE76B" : "\uE76C";
    public double SurfaceOpacity => _settings.BackdropOpacity;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(_statusMessage);

    public bool IsOperationRunning
    {
        get => _isOperationRunning;
        private set => SetProperty(ref _isOperationRunning, value);
    }

    public string OperationTitle
    {
        get => _operationTitle;
        private set => SetProperty(ref _operationTitle, value);
    }

    public string OperationDetail
    {
        get => _operationDetail;
        private set => SetProperty(ref _operationDetail, value);
    }

    public double OperationPercent
    {
        get => _operationPercent;
        private set => SetProperty(ref _operationPercent, value);
    }

    public bool IsOperationIndeterminate
    {
        get => _isOperationIndeterminate;
        private set => SetProperty(ref _isOperationIndeterminate, value);
    }

    public int SelectedCount => Items.Count(i => i.IsSelected);

    public event EventHandler? SettingsUpdated;
    public event EventHandler<ShelfSoundCue>? SoundCueRequested;
    public event EventHandler<(IReadOnlyList<string> Paths, bool OpenPdfTab)>? MediaToolsRequested;
    public event EventHandler<(IReadOnlyList<string> Paths, string? TextOrUrl)>? ShareRequested;

    public void ShowStatus(string message) => ShowTransientStatus(message);

    public void AddDroppedPaths(IEnumerable<string> paths)
    {
        var added = _store.AddPaths(paths);
        if (added.Count > 0)
        {
            IsClipboardViewOpen = false;
            ShowTransientStatus($"Added {added.Count} item{(added.Count == 1 ? "" : "s")}");
            SoundCueRequested?.Invoke(this, ShelfSoundCue.Drop);
        }
    }

    public void AddSmartText(string rawText)
    {
        var added = _store.AddSmartText(rawText);
        if (added is not null)
        {
            IsClipboardViewOpen = false;
            string label = added.Kind switch
            {
                ShelfItemKind.ColorSwatch => $"Color swatch {added.DisplayName}",
                ShelfItemKind.WebLink => $"Link {added.DisplayName}",
                _ => "Text snippet"
            };
            ShowTransientStatus($"Added {label}");
            SoundCueRequested?.Invoke(this, ShelfSoundCue.Drop);
        }
    }

    public bool TryAddVirtualOrImageDrop(IDataObject data)
    {
        var stagedPaths = OleDragDropBridge.ExtractVirtualOrImageDropsToStaging(data, _store.Staging);
        if (stagedPaths.Count == 0)
        {
            return false;
        }

        AddGeneratedStagedPaths(stagedPaths);
        return true;
    }

    public void AddGeneratedStagedPaths(IReadOnlyList<string> paths)
    {
        var added = _store.AddPaths(paths, OwnershipKind.StagedGenerated);
        if (added.Count > 0)
        {
            IsClipboardViewOpen = false;
            ShowTransientStatus($"Added {added.Count} generated file{(added.Count == 1 ? "" : "s")} to shelf");
            SoundCueRequested?.Invoke(this, ShelfSoundCue.Drop);
        }
    }

    public void ToggleActionGrid()
    {
        _settings.ShowActionGrid = !_settings.ShowActionGrid;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(ShowActionGrid));
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleSidebarExpanded()
    {
        _settings.SidebarExpanded = !_settings.SidebarExpanded;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(IsSidebarExpanded));
    }

    public void ToggleTransferMode() =>
        SetTransferMode(_settings.TransferMode == TransferMode.Copy ? TransferMode.Cut : TransferMode.Copy);

    public void SetTransferMode(TransferMode mode)
    {
        if (_settings.TransferMode == mode)
        {
            return;
        }

        _settings.TransferMode = mode;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(IsCopyMode));
        OnPropertyChanged(nameof(IsCutMode));
        OnPropertyChanged(nameof(TransferModeLabel));
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetDockEdge(DockEdge edge)
    {
        if (_settings.DockEdge == edge)
        {
            return;
        }

        _settings.DockEdge = edge;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(CollapseFluentGlyph));
        OnPropertyChanged(nameof(EdgeTabFluentGlyph));
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetTheme(ThemePreference theme)
    {
        if (_settings.Theme == theme)
        {
            return;
        }

        _settings.Theme = theme;
        _settingsStore.Save(_settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetBackdropOpacity(double opacity)
    {
        double clamped = Math.Clamp(opacity, 0.20, 1.0);
        if (Math.Abs(_settings.BackdropOpacity - clamped) < 0.005)
        {
            return;
        }

        _settings.BackdropOpacity = clamped;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(SurfaceOpacity));
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetBehaviorSettings(bool autoSummonOnDrag, bool requireShakeToSummon, bool soundEnabled, bool autoHideAfterDrop)
    {
        _settings.AutoSummonOnDrag = autoSummonOnDrag;
        _settings.RequireShakeToSummon = requireShakeToSummon;
        _settings.SoundEnabled = soundEnabled;
        _settings.AutoHideAfterDrop = autoHideAfterDrop;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(AutoHideAfterDrop));
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleAutoHideAfterDrop()
    {
        _settings.AutoHideAfterDrop = !_settings.AutoHideAfterDrop;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(AutoHideAfterDrop));
        ShowTransientStatus(_settings.AutoHideAfterDrop
            ? "Auto-hide to edge panel: ON"
            : "Auto-hide to edge panel: OFF");
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetAutoCatchSettings(bool screenshots, bool downloads)
    {
        _settings.AutoCatchScreenshots = screenshots;
        _settings.AutoCatchDownloads = downloads;
        _settingsStore.Save(_settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetClipboardSettings(bool enabled, int expiryMinutes)
    {
        _settings.ClipboardHistoryEnabled = enabled;
        _settings.ClipboardExpiryMinutes = expiryMinutes;
        _settingsStore.Save(_settings);
        _clipboardStore.Configure(enabled, expiryMinutes);
        OnPropertyChanged(nameof(IsClipboardEnabled));
        OnPropertyChanged(nameof(ClipboardExpiryLabel));
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleClipboardPin(Guid entryId) => _clipboardStore.TogglePin(entryId);
    public void RemoveClipboardEntry(Guid entryId) => _clipboardStore.Remove(entryId);
    public void ClearClipboardHistory()
    {
        _clipboardStore.ClearAll();
        ShowTransientStatus("Cleared clipboard history");
    }

    public void SetLaunchAtLogin(bool launchAtLogin)
    {
        _settings.LaunchAtLogin = launchAtLogin;
        _settingsStore.Save(_settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SaveShelfDimensions(double width, double height)
    {
        double w = Math.Clamp(Math.Round(width), 220, 1600);
        double h = Math.Clamp(Math.Round(height), 260, 1400);
        if (Math.Abs(_settings.ShelfWidth - w) < 2 && Math.Abs(_settings.ShelfHeight - h) < 2)
        {
            return;
        }

        _settings.ShelfWidth = w;
        _settings.ShelfHeight = h;
        _settingsStore.Save(_settings);
    }

    public async Task ExecuteQuickActionAsync(QuickActionKind action, IReadOnlyList<string>? explicitPaths = null)
    {
        IReadOnlyList<string> targetPaths = explicitPaths is { Count: > 0 }
            ? explicitPaths
            : GetTargetActionPaths();

        if (action is QuickActionKind.MediaTools or QuickActionKind.Images or QuickActionKind.Pdf)
        {
            bool openPdf = action == QuickActionKind.Pdf
                || (action == QuickActionKind.MediaTools
                    && targetPaths.Count > 0
                    && targetPaths.All(PdfProcessingService.IsPdfFile));
            MediaToolsRequested?.Invoke(this, (targetPaths, openPdf));
            return;
        }

        if (action == QuickActionKind.Share)
        {
            string? smartText = explicitPaths is null ? GetPrimarySelectedSmartText() : null;
            ShareRequested?.Invoke(this, (targetPaths, smartText));
            return;
        }

        if (targetPaths.Count == 0)
        {
            ShowTransientStatus("Drop or select files first");
            return;
        }

        if (action == QuickActionKind.CopyPath)
        {
            var copyOutcome = ShellFileOperations.CopyPathsToClipboard(targetPaths);
            ShowTransientStatus(copyOutcome.Summary);
            if (copyOutcome.Succeeded)
            {
                SoundCueRequested?.Invoke(this, ShelfSoundCue.Drop);
            }

            return;
        }

        OperationOutcome outcome = action switch
        {
            QuickActionKind.Zip => await _coordinator.RunAsync(
                "Creating ZIP",
                (progress, ct) => _zipService.CreateArchiveAsync(targetPaths, progress, ct)),

            QuickActionKind.Desktop => await _coordinator.RunAsync(
                _settings.TransferMode == TransferMode.Cut ? "Moving to Desktop" : "Copying to Desktop",
                (progress, ct) => _routingService.RouteToDirectoryAsync(
                    targetPaths,
                    ShellFileOperations.GetDesktopDirectory(),
                    "Desktop",
                    _settings.TransferMode,
                    progress,
                    ct)),

            QuickActionKind.Downloads => await _coordinator.RunAsync(
                _settings.TransferMode == TransferMode.Cut ? "Moving to Downloads" : "Copying to Downloads",
                (progress, ct) => _routingService.RouteToDirectoryAsync(
                    targetPaths,
                    ShellFileOperations.GetDownloadsDirectory(),
                    "Downloads",
                    _settings.TransferMode,
                    progress,
                    ct)),

            QuickActionKind.Compress => await _coordinator.RunAsync(
                "Lossless Compression",
                async (progress, ct) =>
                {
                    var batch = await _compressionService.CompressFilesAsync(targetPaths, CompressionEffort.Medium, progress, ct);
                    return batch.Outcome;
                }),

            QuickActionKind.Trash => await _coordinator.RunAsync(
                "Moving to Recycle Bin",
                (progress, ct) => ShellFileOperations.SendToRecycleBinAsync(targetPaths, progress, ct)),

            _ => new OperationOutcome(false, false, "Unsupported action.")
        };

        if (outcome.GeneratedStagedPaths is { Count: > 0 } generated)
        {
            _store.AddPaths(generated, OwnershipKind.StagedGenerated);
        }

        if (outcome.CompletedRemovedPaths is { Count: > 0 } removed)
        {
            _store.RemoveByPaths(removed, recordInHistory: false);
        }

        ShowTransientStatus(outcome.Summary);

        if (outcome.Succeeded)
        {
            SoundCueRequested?.Invoke(this, action == QuickActionKind.Trash ? ShelfSoundCue.Clear : ShelfSoundCue.Drop);
        }
    }

    public void CancelActiveOperation() => _coordinator.CancelCurrent();

    public ShelfItem? GetPrimarySelectedItem() =>
        Items.FirstOrDefault(i => i.IsSelected)?.Model ?? Items.FirstOrDefault()?.Model;

    public void ToggleStackAll()
    {
        if (_store.HasStackedItems)
        {
            if (_store.UnstackAll())
            {
                SoundCueRequested?.Invoke(this, ShelfSoundCue.Unstack);
            }
        }
        else
        {
            if (_store.StackAll())
            {
                SoundCueRequested?.Invoke(this, ShelfSoundCue.Stack);
            }
        }
    }

    public void SplitStack(Guid stackId)
    {
        if (_store.SplitStack(stackId))
        {
            SoundCueRequested?.Invoke(this, ShelfSoundCue.Unstack);
        }
    }

    public void TogglePinItem(Guid id)
    {
        bool? nowPinned = _store.TogglePin(id, _pinnedStore.PrepareForPin);
        if (nowPinned is null)
        {
            return;
        }

        _pinnedStore.Save(_store.GetPinnedItems());
        ShowTransientStatus(nowPinned.Value
            ? "Pinned - stays across Clear & restarts"
            : "Unpinned item");
        SoundCueRequested?.Invoke(this, ShelfSoundCue.Drop);
    }

    public void RemoveItem(Guid id)
    {
        bool wasPinned = _store.Items.Any(i => i.Id == id && i.IsPinned);
        _store.RemoveItems([id], recordInHistory: true);
        if (wasPinned)
        {
            _pinnedStore.Save(_store.GetPinnedItems());
        }
    }

    public void RemoveSelected()
    {
        var selectedIds = Items.Where(i => i.IsSelected).Select(i => i.Id).ToList();
        if (selectedIds.Count > 0)
        {
            bool anyPinned = Items.Any(i => i.IsSelected && i.IsPinned);
            _store.RemoveItems(selectedIds, recordInHistory: true);
            if (anyPinned)
            {
                _pinnedStore.Save(_store.GetPinnedItems());
            }
        }
    }

    public void RemoveAfterCompletedMove(IEnumerable<Guid> draggedItemIds)
    {
        // Never remove pinned items after drag-out (pinned items always drag as Copy).
        var unpinnedIds = draggedItemIds
            .Where(id => _store.Items.Any(i => i.Id == id && !i.IsPinned))
            .ToList();
        if (unpinnedIds.Count > 0)
        {
            _store.RemoveItems(unpinnedIds, recordInHistory: false);
        }
    }

    public void ClearAll()
    {
        int cleared = _store.ClearAll(recordInHistory: true, includePinned: false);
        if (cleared > 0)
        {
            SoundCueRequested?.Invoke(this, ShelfSoundCue.Clear);
            if (_store.HasPinnedItems)
            {
                ShowTransientStatus($"Cleared {cleared} item{(cleared == 1 ? "" : "s")} (pinned kept)");
            }
        }
        else if (_store.HasPinnedItems)
        {
            ShowTransientStatus("Only pinned items remain (unpin or remove individually)");
        }
    }

    public void RestoreHistoryEntry(Guid historyId)
    {
        var result = _store.RestoreFromHistory(historyId);
        if (result.MissingCount > 0)
        {
            ShowTransientStatus($"{result.MissingCount} item{(result.MissingCount == 1 ? "" : "s")} no longer on disk");
        }
    }

    public void RestoreAllHistory()
    {
        var result = _store.RestoreAllHistory();
        if (result.RestoredCount > 0)
        {
            IsHistoryOpen = false;
        }

        if (result.MissingCount > 0)
        {
            ShowTransientStatus($"Restored {result.RestoredCount}; {result.MissingCount} missing on disk");
        }
    }

    public void ClearHistory() => _store.ClearHistory();

    public void HandleCardClick(ShelfItemViewModel clicked, bool ctrlDown, bool shiftDown)
    {
        if (shiftDown && _lastSelectedAnchorId.HasValue)
        {
            int anchorIdx = IndexOfId(_lastSelectedAnchorId.Value);
            int clickedIdx = Items.IndexOf(clicked);
            if (anchorIdx >= 0 && clickedIdx >= 0)
            {
                int start = Math.Min(anchorIdx, clickedIdx);
                int end = Math.Max(anchorIdx, clickedIdx);
                for (int i = 0; i < Items.Count; i++)
                {
                    Items[i].IsSelected = i >= start && i <= end;
                }

                OnPropertyChanged(nameof(SelectedCount));
                return;
            }
        }

        if (ctrlDown)
        {
            clicked.IsSelected = !clicked.IsSelected;
            _lastSelectedAnchorId = clicked.Id;
        }
        else
        {
            foreach (var item in Items)
            {
                item.IsSelected = ReferenceEquals(item, clicked);
            }

            _lastSelectedAnchorId = clicked.Id;
        }

        OnPropertyChanged(nameof(SelectedCount));
    }

    public void SelectAll()
    {
        foreach (var item in Items)
        {
            item.IsSelected = true;
        }

        OnPropertyChanged(nameof(SelectedCount));
    }

    public void ClearSelection()
    {
        foreach (var item in Items)
        {
            item.IsSelected = false;
        }

        _lastSelectedAnchorId = null;
        OnPropertyChanged(nameof(SelectedCount));
    }

    public (IReadOnlyList<string> FilePaths, IReadOnlyList<Guid> ItemIds, bool ContainsPinned) GetDragPayloadForCard(ShelfItemViewModel card)
    {
        List<ShelfItemViewModel> targets = card.IsSelected && SelectedCount > 1
            ? Items.Where(i => i.IsSelected).ToList()
            : [card];

        var paths = targets
            .SelectMany(t => t.Model.GetAllFilePaths())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ids = targets.Select(t => t.Id).ToList();
        bool containsPinned = targets.Any(t => t.IsPinned);
        return (paths, ids, containsPinned);
    }

    public (IReadOnlyList<string> FilePaths, IReadOnlyList<Guid> ItemIds, bool ContainsPinned) GetDragPayloadForAll()
    {
        var paths = Items
            .SelectMany(i => i.Model.GetAllFilePaths())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ids = Items.Select(i => i.Id).ToList();
        bool containsPinned = Items.Any(i => i.IsPinned);
        return (paths, ids, containsPinned);
    }

    private IReadOnlyList<string> GetTargetActionPaths()
    {
        var selected = Items.Where(i => i.IsSelected).ToList();
        var targets = selected.Count > 0 ? selected : Items.ToList();

        return targets
            .SelectMany(t => t.Model.GetAllFilePaths())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string? GetPrimarySelectedSmartText()
    {
        var selected = Items.FirstOrDefault(i => i.IsSelected && i.IsSmartContent)
                       ?? Items.FirstOrDefault(i => i.IsSmartContent);
        return selected?.Model.LinkUrl ?? selected?.Model.TextContent;
    }

    private void ShowTransientStatus(string message)
    {
        RunOnUi(() =>
        {
            StatusMessage = message;
            _statusClearTimer.Stop();
            if (!string.IsNullOrWhiteSpace(message))
            {
                _statusClearTimer.Start();
            }
        });
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.Invoke(action);
        }
    }

    private int IndexOfId(Guid id)
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private void SyncFromStore()
    {
        var previouslySelected = Items.Where(i => i.IsSelected).Select(i => i.Id).ToHashSet();

        Items.Clear();
        foreach (var item in _store.Items)
        {
            var vm = new ShelfItemViewModel(item)
            {
                IsSelected = previouslySelected.Contains(item.Id)
            };
            Items.Add(vm);
        }

        HistoryEntries.Clear();
        foreach (var entry in _store.History)
        {
            HistoryEntries.Add(new HistoryEntryViewModel(entry));
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasFileItems));
        OnPropertyChanged(nameof(HasStackedItems));
        OnPropertyChanged(nameof(HasPinnedItems));
        OnPropertyChanged(nameof(CanStackOrUnstack));
        OnPropertyChanged(nameof(StackButtonLabel));
        OnPropertyChanged(nameof(ItemBadgeCount));
        OnPropertyChanged(nameof(ItemCountCaption));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(SelectedCount));
    }

    private void SyncClipboardEntries()
    {
        ClipboardEntries.Clear();
        foreach (var entry in _clipboardStore.Entries)
        {
            ClipboardEntries.Add(new ClipboardEntryViewModel(entry));
        }

        OnPropertyChanged(nameof(HasClipboardEntries));
    }
}
