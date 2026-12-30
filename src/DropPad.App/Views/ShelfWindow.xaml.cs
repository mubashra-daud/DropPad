using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DropPad.App.ViewModels;
using DropPad.Core.Models;
using DropPad.Core.Services;
using DropPad.Platform.Windows;

namespace DropPad.App.Views;

public partial class ShelfWindow : Window
{
    private readonly MainShelfViewModel _viewModel;
    private Point _dragStartPoint;
    private ShelfItemViewModel? _pendingDragCard;
    private ClipboardEntryViewModel? _pendingDragClip;
    private bool _pendingDragAll;
    private bool _isDraggingOut;
    private Button? _hoveredActionTile;
    private bool _isExpandedMaximized;
    private Rect _restoreBounds;
    private bool _suppressSizeSave;

    public ShelfWindow(MainShelfViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _suppressSizeSave = true;
        // Migrate previous wider defaults to the sleek narrow portrait proportion (240x520).
        double initialW = viewModel.Settings.ShelfWidth;
        double initialH = viewModel.Settings.ShelfHeight;
        if ((Math.Abs(initialW - 440) < 1 && Math.Abs(initialH - 360) < 1)
            || (Math.Abs(initialW - 384) < 1 && Math.Abs(initialH - 580) < 1)
            || (Math.Abs(initialW - 320) < 1 && Math.Abs(initialH - 560) < 1))
        {
            initialW = 240;
            initialH = 520;
            viewModel.SaveShelfDimensions(initialW, initialH);
        }

        Width = Math.Clamp(initialW, MinWidth, 1600);
        Height = Math.Clamp(initialH, MinHeight, 1400);
        _suppressSizeSave = false;
    }

    public event EventHandler? CollapseOrLockRequested;
    public event EventHandler? HideRequested;
    public event EventHandler? PreferencesRequested;
    public event EventHandler? CaptureScreenshotRequested;
    public event EventHandler<ShelfItem>? PreviewItemRequested;
    public event EventHandler<string>? OcrImageRequested;
    public event EventHandler<string>? CopyExactTextRequested;
    public event EventHandler? PeekMouseEntered;
    public event EventHandler? PeekMouseLeft;
    public event EventHandler? InteractionOccurred;
    public event EventHandler? ItemDroppedOnShelf;
    public event EventHandler? DragOutCompleted;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var isDark = SystemThemeDetector.IsDarkMode(_viewModel.Settings.Theme);
        FloatingWindowHelper.ConfigureFloatingPanel(this, isDark, allowActivation: false);
    }

    public void RefreshBackdrop()
    {
        var isDark = SystemThemeDetector.IsDarkMode(_viewModel.Settings.Theme);
        FloatingWindowHelper.ApplyBackdrop(this, isDark);
    }

    public void DockToEdge(double? preferredCenterY = null)
    {
        if (_isExpandedMaximized)
        {
            return;
        }

        FloatingWindowHelper.PositionAtScreenEdge(this, _viewModel.Settings.DockEdge, marginDip: 6.0, preferredCenterYDip: preferredCenterY);
    }

    public void ToggleMaximize()
    {
        if (!_isExpandedMaximized)
        {
            _restoreBounds = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            var area = FloatingWindowHelper.GetWorkAreaDipForWindow(this);
            _suppressSizeSave = true;
            Left = area.Left + 8;
            Top = area.Top + 8;
            Width = Math.Max(MinWidth, area.Width - 16);
            Height = Math.Max(MinHeight, area.Height - 16);
            _suppressSizeSave = false;
            _isExpandedMaximized = true;
        }
        else
        {
            _suppressSizeSave = true;
            Width = Math.Max(MinWidth, _restoreBounds.Width);
            Height = Math.Max(MinHeight, _restoreBounds.Height);
            Left = _restoreBounds.Left;
            Top = _restoreBounds.Top;
            _suppressSizeSave = false;
            _isExpandedMaximized = false;
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_suppressSizeSave || _isExpandedMaximized || !IsLoaded)
        {
            return;
        }

        _viewModel.SaveShelfDimensions(ActualWidth, ActualHeight);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            if (_isExpandedMaximized)
            {
                ToggleMaximize();
            }

            InteractionOccurred?.Invoke(this, EventArgs.Empty);
            DragMove();
        }
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.IsPeeking)
        {
            InteractionOccurred?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_viewModel.IsPeeking || _viewModel.Settings.AutoHideAfterDrop)
        {
            PeekMouseEntered?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        if ((_viewModel.IsPeeking || _viewModel.Settings.AutoHideAfterDrop) && !_isDraggingOut && !_viewModel.IsDragOver)
        {
            PeekMouseLeft?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Window_PreviewDragEnter(object sender, DragEventArgs e)
    {
        HandleDragOverRouting(e);
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        HandleDragOverRouting(e);
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e)
    {
        _viewModel.IsDragOver = false;
        ClearHoveredActionTile();
    }

    private async void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        _viewModel.IsDragOver = false;
        var tile = FindActionTile(e.OriginalSource as DependencyObject);
        ClearHoveredActionTile();

        if (_isDraggingOut)
        {
            e.Handled = true;
            return;
        }

        var paths = OleDragDropBridge.ExtractDroppedPaths(e.Data);
        if (paths.Count > 0)
        {
            if (tile is not null && TryParseActionKind(tile.Tag, out var actionKind))
            {
                e.Handled = true;
                await _viewModel.ExecuteQuickActionAsync(actionKind, paths);
                return;
            }

            _viewModel.AddDroppedPaths(paths);
            ItemDroppedOnShelf?.Invoke(this, EventArgs.Empty);

            e.Handled = true;
            return;
        }

        var text = OleDragDropBridge.ExtractDroppedText(e.Data);
        if (!string.IsNullOrWhiteSpace(text))
        {
            _viewModel.AddSmartText(text);
            ItemDroppedOnShelf?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true;
    }

    private void HandleDragOverRouting(DragEventArgs e)
    {
        if (_isDraggingOut || !OleDragDropBridge.CanAcceptDrop(e.Data))
        {
            _viewModel.IsDragOver = false;
            ClearHoveredActionTile();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var tile = FindActionTile(e.OriginalSource as DependencyObject);
        if (tile is not null)
        {
            _viewModel.IsDragOver = false;
            SetHoveredActionTile(tile);
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            ClearHoveredActionTile();
            _viewModel.IsDragOver = true;
            e.Effects = DragDropEffects.Copy;
        }

        e.Handled = true;
    }

    private void SetHoveredActionTile(Button tile)
    {
        if (ReferenceEquals(_hoveredActionTile, tile))
        {
            return;
        }

        ClearHoveredActionTile();
        _hoveredActionTile = tile;
        bool isTrash = tile.Tag is string s && s.Equals("Trash", StringComparison.OrdinalIgnoreCase);
        tile.BorderBrush = (System.Windows.Media.Brush)FindResource(isTrash ? "DangerBrush" : "AccentBrush");
        tile.Background = (System.Windows.Media.Brush)FindResource(isTrash ? "DangerFillBrush" : "DropHighlightBrush");
    }

    private void ClearHoveredActionTile()
    {
        if (_hoveredActionTile is not null)
        {
            _hoveredActionTile.ClearValue(BorderBrushProperty);
            _hoveredActionTile.ClearValue(BackgroundProperty);
            _hoveredActionTile = null;
        }
    }

    private Button? FindActionTile(DependencyObject? source)
    {
        if (source is null)
        {
            return null;
        }

        var btn = FindAncestor<Button>(source);
        if (btn is not null && TryParseActionKind(btn.Tag, out _))
        {
            return btn;
        }

        return null;
    }

    private static bool TryParseActionKind(object? tag, out QuickActionKind kind)
    {
        if (tag is string s && Enum.TryParse(s, ignoreCase: true, out kind))
        {
            return true;
        }

        kind = default;
        return false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _viewModel.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.ClearSelection();
            e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.Back)
        {
            _viewModel.RemoveSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            if (_viewModel.GetPrimarySelectedItem() is { } item)
            {
                PreviewItemRequested?.Invoke(this, item);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.V && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            HandlePasteFromClipboard();
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            PreferencesRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    private void HandlePasteFromClipboard()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null) return;

            var paths = OleDragDropBridge.ExtractDroppedPaths(data);
            if (paths.Count > 0)
            {
                _viewModel.AddDroppedPaths(paths);
                return;
            }

            var text = OleDragDropBridge.ExtractDroppedText(data);
            if (!string.IsNullOrWhiteSpace(text))
            {
                _viewModel.AddSmartText(text);
            }
        }
        catch
        {
        }
    }

    private void ItemCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindAncestor<Button>(dep) is not null)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ShelfItemViewModel card })
        {
            _dragStartPoint = e.GetPosition(this);
            _pendingDragCard = card;
            _pendingDragAll = false;

            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

            // Preserve existing multi-selection when pressing down on an already-selected card to drag all selected.
            if (!(card.IsSelected && _viewModel.SelectedCount > 1 && !ctrl && !shift))
            {
                _viewModel.HandleCardClick(card, ctrl, shift);
            }
        }
    }

    private void ItemCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pendingDragCard is null || _isDraggingOut)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var card = _pendingDragCard;
        _pendingDragCard = null;
        if (card.IsSmartContent && !string.IsNullOrEmpty(card.Model.TextContent))
        {
            _isDraggingOut = true;
            try
            {
                OleDragDropBridge.StartTextDrag(this, card.Model.TextContent);
            }
            finally
            {
                _isDraggingOut = false;
                DragOutCompleted?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var (paths, ids, containsPinned) = _viewModel.GetDragPayloadForCard(card);
        ExecuteDragOut(paths, ids, containsPinned);
    }

    private void DragAllPill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
        _pendingDragAll = true;
        _pendingDragCard = null;
    }

    private void DragAllPill_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !_pendingDragAll || _isDraggingOut)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pendingDragAll = false;
        var (paths, ids, containsPinned) = _viewModel.GetDragPayloadForAll();
        ExecuteDragOut(paths, ids, containsPinned);
    }

    private void ExecuteDragOut(IReadOnlyList<string> paths, IReadOnlyList<Guid> ids, bool containsPinned)
    {
        if (paths.Count == 0)
        {
            return;
        }

        // Pinned items always drag as Copy so your pinned originals are never accidentally moved off disk.
        var effectiveMode = containsPinned ? TransferMode.Copy : _viewModel.Settings.TransferMode;

        _isDraggingOut = true;
        try
        {
            var result = OleDragDropBridge.StartFileDrag(this, paths, effectiveMode);
            if (effectiveMode == TransferMode.Cut && result.HasFlag(DragDropEffects.Move))
            {
                _viewModel.RemoveAfterCompletedMove(ids);
            }
        }
        finally
        {
            _isDraggingOut = false;
            DragOutCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ToggleModeBtn_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleTransferMode();
    private void ToggleAutoHideBtn_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleAutoHideAfterDrop();
    private void CaptureBtn_Click(object sender, RoutedEventArgs e) => CaptureScreenshotRequested?.Invoke(this, EventArgs.Empty);

    private void PinCardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
        {
            _viewModel.TogglePinItem(id);
        }
    }

    private void OcrCardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ShelfItem { FilePath: { } path } })
        {
            OcrImageRequested?.Invoke(this, path);
        }
    }
    private void CopyModeBtn_Click(object sender, RoutedEventArgs e) => _viewModel.SetTransferMode(TransferMode.Copy);
    private void CutModeBtn_Click(object sender, RoutedEventArgs e) => _viewModel.SetTransferMode(TransferMode.Cut);
    private void ToggleGridBtn_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleActionGrid();
    private void FilesTabBtn_Click(object sender, RoutedEventArgs e) => _viewModel.IsClipboardViewOpen = false;
    private void ClipboardViewBtn_Click(object sender, RoutedEventArgs e) => _viewModel.IsClipboardViewOpen = true;
    private void ClipboardTabBtn_Click(object sender, RoutedEventArgs e) => _viewModel.IsClipboardViewOpen = !_viewModel.IsClipboardViewOpen;

    private void ClipboardInlineToggle_Click(object sender, RoutedEventArgs e)
    {
        bool enable = ClipboardInlineToggle.IsChecked == true;
        _viewModel.SetClipboardSettings(enable, _viewModel.Settings.ClipboardExpiryMinutes);
    }

    private void ClearClipboardBtn_Click(object sender, RoutedEventArgs e) => _viewModel.ClearClipboardHistory();

    private void ClipboardCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindAncestor<Button>(dep) is not null)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ClipboardEntryViewModel clip })
        {
            _dragStartPoint = e.GetPosition(this);
            _pendingDragClip = clip;
            CopyExactTextRequested?.Invoke(this, clip.ExactText);
            _viewModel.ShowStatus("Copied exact text");
        }
    }

    private void ClipboardCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pendingDragClip is null || _isDraggingOut)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var clip = _pendingDragClip;
        _pendingDragClip = null;
        _isDraggingOut = true;
        try
        {
            OleDragDropBridge.StartTextDrag(this, clip.ExactText);
        }
        finally
        {
            _isDraggingOut = false;
            DragOutCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    private void PinClipboardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
        {
            _viewModel.ToggleClipboardPin(id);
        }
    }

    private void RemoveClipboardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
        {
            _viewModel.RemoveClipboardEntry(id);
        }
    }

    private void PreviewClipboardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntry entry })
        {
            PreviewItemRequested?.Invoke(this, ShelfItem.CreateTextSnippet(entry.ExactText));
        }
    }

    private void OpenSmartLinkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ShelfItem item }
            && !string.IsNullOrWhiteSpace(item.LinkUrl)
            && Uri.TryCreate(item.LinkUrl.Trim(), UriKind.Absolute, out var uri)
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
    }

    private void CopySmartContentBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ShelfItem item } && !string.IsNullOrEmpty(item.TextContent))
        {
            CopyExactTextRequested?.Invoke(this, item.TextContent);
            _viewModel.ShowStatus(item.Kind == ShelfItemKind.ColorSwatch
                ? $"Copied {item.DisplayName}"
                : "Copied to clipboard");
        }
    }

    private void HistoryBtn_Click(object sender, RoutedEventArgs e) => _viewModel.IsHistoryOpen = !_viewModel.IsHistoryOpen;
    private void PreferencesBtn_Click(object sender, RoutedEventArgs e) => PreferencesRequested?.Invoke(this, EventArgs.Empty);
    private void MaximizeBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void CollapseBtn_Click(object sender, RoutedEventArgs e) => CollapseOrLockRequested?.Invoke(this, EventArgs.Empty);
    private void HideBtn_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke(this, EventArgs.Empty);
    private void StackBtn_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleStackAll();
    private void SelectAllBtn_Click(object sender, RoutedEventArgs e) => _viewModel.SelectAll();
    private void ClearBtn_Click(object sender, RoutedEventArgs e) => _viewModel.ClearAll();
    private void RestoreAllHistoryBtn_Click(object sender, RoutedEventArgs e) => _viewModel.RestoreAllHistory();
    private void ClearHistoryBtn_Click(object sender, RoutedEventArgs e) => _viewModel.ClearHistory();
    private void CancelOpBtn_Click(object sender, RoutedEventArgs e) => _viewModel.CancelActiveOperation();

    private async void ActionTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && TryParseActionKind(btn.Tag, out var actionKind))
        {
            await _viewModel.ExecuteQuickActionAsync(actionKind);
        }
    }

    private void PreviewCardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ShelfItem item })
        {
            PreviewItemRequested?.Invoke(this, item);
        }
    }

    private void SplitStackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
        {
            _viewModel.SplitStack(id);
        }
    }

    private void RemoveCardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
        {
            _viewModel.RemoveItem(id);
        }
    }

    private void RestoreHistoryEntryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
        {
            _viewModel.RestoreHistoryEntry(id);
        }
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        var node = current;
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }

            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }

        return null;
    }
}
