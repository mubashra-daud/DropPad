using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DropPad.App.ViewModels;
using DropPad.App.Views;
using DropPad.Core.Models;
using DropPad.Core.Services;
using DropPad.Media;
using DropPad.Platform.Windows;

namespace DropPad.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\DropPad_Windows_SingleInstance_v1";

    private Mutex? _singleInstanceMutex;
    private StagingManager? _staging;
    private SettingsStore? _settingsStore;
    private PinnedItemsStore? _pinnedStore;
    private ShelfStore? _shelfStore;
    private ClipboardStore? _clipboardStore;
    private OperationCoordinator? _coordinator;
    private ImageProcessingService? _imageService;
    private PdfProcessingService? _pdfService;
    private LosslessCompressionService? _compressionService;
    private BackgroundModelStore? _bgModelStore;
    private BackgroundRemovalService? _bgRemovalService;
    private MainShelfViewModel? _viewModel;
    private ShelfWindow? _shelfWindow;
    private EdgeTabWindow? _edgeTabWindow;
    private QuickPreviewWindow? _quickPreviewWindow;
    private PreferencesWindow? _preferencesWindow;
    private MediaToolsWindow? _mediaToolsWindow;
    private SystemTrayService? _trayService;
    private GlobalHotkeyManager? _hotkeyManager;
    private GlobalDragMonitor? _dragMonitor;
    private ClipboardMonitor? _clipboardMonitor;
    private FolderWatchService? _folderWatchService;
    private IpcCommandBridge? _ipcBridge;
    private SoundFeedbackService? _soundService;
    private DispatcherTimer? _autoHideEmptyTimer;
    private DispatcherTimer? _autoCollapseAfterDropTimer;
    private DispatcherTimer? _peekLeaveTimer;
    private DispatcherTimer? _clipboardExpiryTimer;

    private bool _isCollapsed;
    private bool _autoSummonedWhileEmpty;
    private bool _isCapturingScreenshot;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? pipedStdin = ReadRedirectedStdinIfPresent(e.Args);
        var startupCommand = CommandParser.ParseArguments(e.Args, pipedStdin);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            // Forward CLI / Explorer Context Menu / dropshelf:// command to the running instance.
            var commandToForward = startupCommand ?? new ShelfCommandRequest([], Toggle: true);
            IpcCommandBridge.TrySendToRunningInstance(commandToForward);
            Shutdown();
            return;
        }

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        MigrateLegacyDropShelfDataIfNeeded();

        _staging = new StagingManager();
        _staging.PurgeAll();

        _settingsStore = new SettingsStore();
        var settings = _settingsStore.Load();

        _pinnedStore = new PinnedItemsStore();
        _shelfStore = new ShelfStore(_staging);
        _shelfStore.LoadPinnedItems(_pinnedStore.Load());
        _clipboardStore = new ClipboardStore();
        _clipboardStore.Configure(settings.ClipboardHistoryEnabled, settings.ClipboardExpiryMinutes);

        _coordinator = new OperationCoordinator();
        var zipService = new ZipArchiveService(_staging);
        var routingService = new FileRoutingService();
        ImageProcessingService.FallbackIdentifier = WicImageDecoder.TryIdentify;
        ImageProcessingService.FallbackDecoder = WicImageDecoder.TryDecodeRgba32;
        _imageService = new ImageProcessingService(_staging);
        _pdfService = new PdfProcessingService(_staging);
        _compressionService = new LosslessCompressionService(_staging);
        _bgModelStore = new BackgroundModelStore();
        _bgModelStore.CleanupAbandonedPartFiles();
        _bgRemovalService = new BackgroundRemovalService(_staging, _bgModelStore);

        _viewModel = new MainShelfViewModel(
            _shelfStore,
            _clipboardStore,
            _pinnedStore,
            _settingsStore,
            settings,
            _coordinator,
            zipService,
            routingService,
            _compressionService);
        _soundService = new SoundFeedbackService { Enabled = settings.SoundEnabled };

        ApplyTheme(settings.Theme);

        _shelfWindow = new ShelfWindow(_viewModel);
        _edgeTabWindow = new EdgeTabWindow(_viewModel);

        _autoHideEmptyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _autoHideEmptyTimer.Tick += (_, _) =>
        {
            _autoHideEmptyTimer.Stop();
            if (_autoSummonedWhileEmpty && _shelfStore.IsEmpty && _viewModel is { IsDragOver: false })
            {
                _autoSummonedWhileEmpty = false;
                HideAll();
            }
        };

        _autoCollapseAfterDropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _autoCollapseAfterDropTimer.Tick += (_, _) =>
        {
            _autoCollapseAfterDropTimer.Stop();
            if (_shelfStore is { IsEmpty: false }
                && _viewModel is { IsDragOver: false, IsOperationRunning: false }
                && !IsChildDialogOpen())
            {
                CollapseToEdgeTab();
            }
        };

        _peekLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _peekLeaveTimer.Tick += (_, _) =>
        {
            _peekLeaveTimer.Stop();
            if (_shelfWindow is { IsVisible: true, IsMouseOver: false }
                && _shelfStore is { IsEmpty: false }
                && _viewModel is { IsDragOver: false, IsOperationRunning: false }
                && !IsChildDialogOpen()
                && ((_isCollapsed && _viewModel.IsPeeking) || _viewModel.Settings.AutoHideAfterDrop))
            {
                CollapseToEdgeTab();
            }
        };

        _clipboardExpiryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clipboardExpiryTimer.Tick += (_, _) => _clipboardStore?.PurgeExpired();
        _clipboardExpiryTimer.Start();

        WireWindowEvents();

        if (startMinimized)
        {
            _ = new WindowInteropHelper(_shelfWindow).EnsureHandle();
        }
        else
        {
            ShowShelfExpanded();
        }

        _hotkeyManager = new GlobalHotkeyManager();
        _hotkeyManager.RegisterToggleShelfHotkey(_shelfWindow);
        _hotkeyManager.HotkeyPressed += (_, _) => Dispatcher.Invoke(ToggleShelfVisibility);
        _hotkeyManager.CaptureScreenshotPressed += (_, _) => _ = Dispatcher.InvokeAsync(CaptureScreenshotToShelfAsync);

        _folderWatchService = new FolderWatchService();
        _folderWatchService.FileCaught += (_, caught) => Dispatcher.Invoke(() => OnFolderFileCaught(caught));
        _folderWatchService.Configure(settings.AutoCatchScreenshots, settings.AutoCatchDownloads);

        _clipboardMonitor = new ClipboardMonitor { Enabled = settings.ClipboardHistoryEnabled };
        _clipboardMonitor.Attach(_shelfWindow);
        _clipboardMonitor.PlainTextCaptured += (_, text) => Dispatcher.Invoke(() =>
        {
            var res = _clipboardStore.CaptureText(text);
            if (!res.Captured && !string.IsNullOrWhiteSpace(res.Message))
            {
                _viewModel.ShowStatus(res.Message);
            }
        });
        _clipboardMonitor.SensitiveClearRequested += (_, _) => Dispatcher.Invoke(() => _clipboardStore.ClearAll());

        _dragMonitor = new GlobalDragMonitor(Dispatcher)
        {
            AutoSummonOnDrag = settings.AutoSummonOnDrag,
            RequireShakeToSummon = settings.RequireShakeToSummon
        };
        _dragMonitor.SummonRequested += (_, _) => OnDragSummonRequested();
        _dragMonitor.DragEnded += (_, _) => OnDragMonitorEnded();
        _dragMonitor.Start();

        _ipcBridge = new IpcCommandBridge();
        _ipcBridge.CommandReceived += (_, cmd) => Dispatcher.Invoke(() => ExecuteRemoteCommand(cmd));
        _ipcBridge.StartServer();

        _trayService = new SystemTrayService();
        _trayService.SyncState(settings, _shelfStore.TotalLeafCount);
        _trayService.ToggleShelfRequested += (_, _) => Dispatcher.Invoke(ToggleShelfVisibility);
        _trayService.CaptureScreenshotRequested += (_, _) => _ = Dispatcher.InvokeAsync(CaptureScreenshotToShelfAsync);
        _trayService.ShowClipboardRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            ShowShelfExpanded();
            _viewModel.IsClipboardViewOpen = true;
        });
        _trayService.ToggleCollapseRequested += (_, _) => Dispatcher.Invoke(ToggleCollapseState);
        _trayService.AutoHideAfterDropToggled += (_, _) => Dispatcher.Invoke(() => _viewModel.ToggleAutoHideAfterDrop());
        _trayService.PreferencesRequested += (_, _) => Dispatcher.Invoke(ShowPreferences);
        _trayService.ClearShelfRequested += (_, _) => Dispatcher.Invoke(() => _viewModel.ClearAll());
        _trayService.TransferModeChanged += (_, mode) => Dispatcher.Invoke(() => _viewModel.SetTransferMode(mode));
        _trayService.DockEdgeChanged += (_, edge) => Dispatcher.Invoke(() => _viewModel.SetDockEdge(edge));
        _trayService.ThemeChanged += (_, theme) => Dispatcher.Invoke(() => _viewModel.SetTheme(theme));
        _trayService.ExitRequested += (_, _) => Dispatcher.Invoke(Shutdown);

        _shelfStore.Changed += (_, _) => Dispatcher.Invoke(OnShelfStoreChanged);
        _viewModel.SettingsUpdated += (_, _) => Dispatcher.Invoke(OnSettingsUpdated);
        _viewModel.SoundCueRequested += (_, cue) => _soundService?.Play(cue);
        _viewModel.MediaToolsRequested += (_, req) => Dispatcher.Invoke(() =>
            ShowMediaTools(req.Paths, req.OpenPdfTab ? MediaToolsTab.Pdf : MediaToolsTab.Convert));
        _viewModel.ShareRequested += async (_, req) => await HandleShareRequestedAsync(req.Paths, req.TextOrUrl);

        if (startupCommand is not null)
        {
            ExecuteRemoteCommand(startupCommand);
        }
    }

    private void WireWindowEvents()
    {
        if (_shelfWindow is null || _edgeTabWindow is null || _viewModel is null)
        {
            return;
        }

        _shelfWindow.CollapseOrLockRequested += (_, _) =>
        {
            _autoSummonedWhileEmpty = false;
            if (_viewModel.IsPeeking)
            {
                ShowShelfExpanded();
            }
            else
            {
                CollapseToEdgeTab();
            }
        };

        _shelfWindow.HideRequested += (_, _) => HideAll();
        _shelfWindow.PreferencesRequested += (_, _) => ShowPreferences();
        _shelfWindow.CaptureScreenshotRequested += async (_, _) => await CaptureScreenshotToShelfAsync();
        _shelfWindow.PreviewItemRequested += async (_, item) => await ShowQuickPreviewAsync(item);
        _shelfWindow.OcrImageRequested += async (_, path) => await ExtractTextViaOcrAsync(path);
        _shelfWindow.CopyExactTextRequested += (_, exactText) => _clipboardMonitor?.CopyExactText(exactText);

        _shelfWindow.InteractionOccurred += (_, _) =>
        {
            _autoSummonedWhileEmpty = false;
            _autoHideEmptyTimer?.Stop();
            _peekLeaveTimer?.Stop();
            // When Auto-Hide After Drop is ON, clicking inside a peeking shelf keeps peek mode active
            // so dragging out or moving the mouse away smoothly tucks it back into the edge panel.
            if (_viewModel.IsPeeking && !_viewModel.Settings.AutoHideAfterDrop)
            {
                _isCollapsed = false;
                _viewModel.IsPeeking = false;
            }
        };

        _shelfWindow.PeekMouseEntered += (_, _) =>
        {
            _peekLeaveTimer?.Stop();
        };

        _shelfWindow.PeekMouseLeft += (_, _) =>
        {
            if (_isCollapsed && _viewModel.IsPeeking)
            {
                _peekLeaveTimer?.Stop();
                _peekLeaveTimer?.Start();
            }
        };

        _shelfWindow.ItemDroppedOnShelf += (_, _) =>
        {
            if ((_isCollapsed && _viewModel.IsPeeking) || _viewModel.Settings.AutoHideAfterDrop)
            {
                _peekLeaveTimer?.Stop();
                _autoCollapseAfterDropTimer?.Stop();
                _autoCollapseAfterDropTimer?.Start();
            }
        };

        _shelfWindow.DragOutCompleted += (_, _) =>
        {
            if (_shelfStore is { IsEmpty: false }
                && ((_isCollapsed && _viewModel.IsPeeking) || _viewModel.Settings.AutoHideAfterDrop))
            {
                _peekLeaveTimer?.Stop();
                _peekLeaveTimer?.Start();
            }
        };

        _edgeTabWindow.PeekRequested += (_, _) => PeekShelfFromEdgeTab();
        _edgeTabWindow.UncollapseRequested += (_, _) => ShowShelfExpanded();
    }

    private void ExecuteRemoteCommand(ShelfCommandRequest cmd)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (cmd.AddPaths.Count > 0)
        {
            _viewModel.AddDroppedPaths(cmd.AddPaths);
            ShowShelfExpanded();
        }

        if (!string.IsNullOrEmpty(cmd.AddText))
        {
            _viewModel.AddSmartText(cmd.AddText);
            ShowShelfExpanded();
        }

        if (cmd.SetTheme.HasValue) _viewModel.SetTheme(cmd.SetTheme.Value);
        if (cmd.SetMode.HasValue) _viewModel.SetTransferMode(cmd.SetMode.Value);
        if (cmd.Clear) _viewModel.ClearAll();
        if (cmd.Stack && !_viewModel.HasStackedItems) _viewModel.ToggleStackAll();
        if (cmd.Unstack && _viewModel.HasStackedItems) _viewModel.ToggleStackAll();
        if (cmd.ToggleGrid) _viewModel.ToggleActionGrid();
        if (cmd.ToggleHistory)
        {
            ShowShelfExpanded();
            _viewModel.IsHistoryOpen = !_viewModel.IsHistoryOpen;
        }

        if (cmd.ToggleClipboard)
        {
            ShowShelfExpanded();
            _viewModel.IsClipboardViewOpen = !_viewModel.IsClipboardViewOpen;
        }

        if (cmd.Collapse) CollapseToEdgeTab();
        if (cmd.Uncollapse) ShowShelfExpanded();
        if (cmd.Toggle) ToggleShelfVisibility();
    }

    private async Task HandleShareRequestedAsync(IReadOnlyList<string> paths, string? textOrUrl)
    {
        if (_shelfWindow is null || _viewModel is null)
        {
            return;
        }

        var outcome = await WindowsShareService.ShareAsync(_shelfWindow, paths, textOrUrl);
        _viewModel.ShowStatus(outcome.Summary);
    }

    private void OnDragSummonRequested()
    {
        if (_shelfWindow is null || _shelfStore is null || _viewModel is null)
        {
            return;
        }

        _autoHideEmptyTimer?.Stop();

        if (_isCollapsed)
        {
            PeekShelfFromEdgeTab();
            return;
        }

        if (!_shelfWindow.IsVisible)
        {
            _autoSummonedWhileEmpty = _shelfStore.IsEmpty;
            ShowShelfExpanded();
        }
    }

    private void OnDragMonitorEnded()
    {
        if (_autoSummonedWhileEmpty && _shelfStore is { IsEmpty: true })
        {
            _autoHideEmptyTimer?.Stop();
            _autoHideEmptyTimer?.Start();
        }
        else
        {
            _autoSummonedWhileEmpty = false;
        }
    }

    private async Task ShowQuickPreviewAsync(ShelfItem item)
    {
        if (_shelfWindow is null || _viewModel is null)
        {
            return;
        }

        bool isDark = SystemThemeDetector.IsDarkMode(_viewModel.Settings.Theme);
        if (_quickPreviewWindow is null)
        {
            _quickPreviewWindow = new QuickPreviewWindow(isDark);
            _quickPreviewWindow.OcrImageRequested += async (_, path) => await ExtractTextViaOcrAsync(path);
        }
        else
        {
            _quickPreviewWindow.RefreshBackdrop(isDark);
        }

        await _quickPreviewWindow.ShowForItemAsync(item, _shelfWindow, _viewModel.Settings.DockEdge);
    }

    private void ShowPreferences()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_preferencesWindow is null)
        {
            _preferencesWindow = new PreferencesWindow(_viewModel);
        }
        else
        {
            _preferencesWindow.RefreshBackdrop();
        }

        if (_shelfWindow is { IsVisible: true })
        {
            _preferencesWindow.Owner = _shelfWindow;
        }

        _preferencesWindow.Topmost = true;
        if (!_preferencesWindow.IsVisible)
        {
            _preferencesWindow.Show();
        }

        _preferencesWindow.Activate();
    }

    private void ShowMediaTools(IReadOnlyList<string> paths, MediaToolsTab tab)
    {
        if (_viewModel is null
            || _coordinator is null
            || _imageService is null
            || _pdfService is null
            || _compressionService is null
            || _bgModelStore is null
            || _bgRemovalService is null)
        {
            return;
        }

        if (_mediaToolsWindow is null)
        {
            _mediaToolsWindow = new MediaToolsWindow(
                _viewModel,
                _coordinator,
                _imageService,
                _pdfService,
                _compressionService,
                _bgModelStore,
                _bgRemovalService,
                generated => Dispatcher.Invoke(() =>
                {
                    _viewModel.AddGeneratedStagedPaths(generated);
                    ShowShelfExpanded();
                }));
        }
        else
        {
            _mediaToolsWindow.RefreshBackdrop();
        }

        if (_shelfWindow is { IsVisible: true })
        {
            _mediaToolsWindow.Owner = _shelfWindow;
        }

        _mediaToolsWindow.OpenWithSources(paths, tab);
    }

    private void OnShelfStoreChanged()
    {
        if (_viewModel is null || _shelfStore is null)
        {
            return;
        }

        if (!_shelfStore.IsEmpty)
        {
            _autoSummonedWhileEmpty = false;
            _autoHideEmptyTimer?.Stop();
        }

        _trayService?.SyncState(_viewModel.Settings, _shelfStore.TotalLeafCount);

        if (_shelfStore.IsEmpty && _isCollapsed)
        {
            _isCollapsed = false;
            _viewModel.IsPeeking = false;
            _edgeTabWindow?.Hide();
            _shelfWindow?.Hide();
        }
    }

    private void OnSettingsUpdated()
    {
        if (_viewModel is null || _shelfStore is null)
        {
            return;
        }

        var settings = _viewModel.Settings;
        ApplyTheme(settings.Theme);

        bool isDark = SystemThemeDetector.IsDarkMode(settings.Theme);
        _shelfWindow?.RefreshBackdrop();
        _edgeTabWindow?.RefreshBackdrop();
        _quickPreviewWindow?.RefreshBackdrop(isDark);
        _preferencesWindow?.RefreshBackdrop();
        _mediaToolsWindow?.RefreshBackdrop();

        if (_dragMonitor is not null)
        {
            _dragMonitor.AutoSummonOnDrag = settings.AutoSummonOnDrag;
            _dragMonitor.RequireShakeToSummon = settings.RequireShakeToSummon;
        }

        if (_clipboardMonitor is not null)
        {
            _clipboardMonitor.Enabled = settings.ClipboardHistoryEnabled;
        }

        if (_soundService is not null)
        {
            _soundService.Enabled = settings.SoundEnabled;
        }

        if (!settings.AutoHideAfterDrop && _isCollapsed && _viewModel.IsPeeking)
        {
            _peekLeaveTimer?.Stop();
            _autoCollapseAfterDropTimer?.Stop();
            _isCollapsed = false;
            _viewModel.IsPeeking = false;
        }

        _folderWatchService?.Configure(settings.AutoCatchScreenshots, settings.AutoCatchDownloads);

        if (_shelfWindow?.IsVisible == true)
        {
            _shelfWindow.DockToEdge();
        }

        if (_edgeTabWindow?.IsVisible == true)
        {
            _edgeTabWindow.DockToEdge();
        }

        _trayService?.SyncState(settings, _shelfStore.TotalLeafCount);
    }

    private void OnFolderFileCaught(CaughtFileEventArgs caught)
    {
        if (_shelfStore is null || _viewModel is null)
        {
            return;
        }

        var added = _shelfStore.AddPaths([caught.FullPath]);
        if (added.Count > 0)
        {
            _viewModel.IsClipboardViewOpen = false;
            _viewModel.ShowStatus($"Caught new {caught.SourceLabel}: {Path.GetFileName(caught.FullPath)}");
            _soundService?.Play(ShelfSoundCue.Drop);
            ShowShelfExpanded();
        }
    }

    private async Task CaptureScreenshotToShelfAsync()
    {
        if (_isCapturingScreenshot || _staging is null || _viewModel is null)
        {
            return;
        }

        _isCapturingScreenshot = true;
        bool wasShelfVisible = _shelfWindow?.IsVisible == true;
        bool wasCollapsed = _isCollapsed;

        try
        {
            _quickPreviewWindow?.Hide();
            _shelfWindow?.Hide();
            _edgeTabWindow?.Hide();

            // Let DWM finish hiding the shelf before capturing the desktop pixels.
            await Task.Delay(110);

            using var snapshot = ScreenCaptureService.CaptureVirtualScreen();
            var overlay = new ScreenCaptureOverlayWindow(snapshot);
            bool? captured = overlay.ShowDialog();

            if (captured == true && overlay.SelectedNormalizedRect is { } normRect)
            {
                string stagedPng = snapshot.SaveNormalizedCropToStaging(normRect, _staging);
                _viewModel.AddGeneratedStagedPaths([stagedPng]);
                _viewModel.ShowStatus("Captured screenshot to shelf");
                ShowShelfExpanded();
            }
            else if (wasCollapsed)
            {
                CollapseToEdgeTab();
            }
            else if (wasShelfVisible)
            {
                ShowShelfExpanded();
            }
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Screenshot failed: {ex.Message}");
            if (wasShelfVisible)
            {
                ShowShelfExpanded();
            }
        }
        finally
        {
            _isCapturingScreenshot = false;
        }
    }

    private async Task ExtractTextViaOcrAsync(string imagePath)
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.ShowStatus("Extracting text via Windows OCR…");
        var result = await WindowsOcrService.ExtractTextAsync(imagePath);

        if (!result.Succeeded)
        {
            _viewModel.ShowStatus(result.Summary);
            return;
        }

        _clipboardMonitor?.CopyExactText(result.ExtractedText);
        _viewModel.AddSmartText(result.ExtractedText);
        _viewModel.ShowStatus($"Copied OCR text ({result.ExtractedText.Length} chars) & added to shelf");
    }

    private void ToggleShelfVisibility()
    {
        if (_shelfWindow is null || _edgeTabWindow is null)
        {
            return;
        }

        _autoSummonedWhileEmpty = false;
        _autoHideEmptyTimer?.Stop();

        if (_shelfWindow.IsVisible || _edgeTabWindow.IsVisible)
        {
            HideAll();
        }
        else
        {
            ShowShelfExpanded();
        }
    }

    private void ToggleCollapseState()
    {
        if (_isCollapsed)
        {
            ShowShelfExpanded();
        }
        else
        {
            CollapseToEdgeTab();
        }
    }

    private void ShowShelfExpanded()
    {
        if (_shelfWindow is null || _edgeTabWindow is null || _viewModel is null)
        {
            return;
        }

        _autoCollapseAfterDropTimer?.Stop();
        _peekLeaveTimer?.Stop();
        _isCollapsed = false;
        _viewModel.IsPeeking = false;
        _edgeTabWindow.Hide();

        if (!_shelfWindow.IsVisible)
        {
            _shelfWindow.Show();
        }

        _shelfWindow.DockToEdge();
    }

    private void CollapseToEdgeTab()
    {
        if (_shelfWindow is null || _edgeTabWindow is null || _viewModel is null || _shelfStore is null)
        {
            return;
        }

        _autoCollapseAfterDropTimer?.Stop();
        _peekLeaveTimer?.Stop();

        if (_shelfStore.IsEmpty)
        {
            HideAll();
            return;
        }

        double centerY = _shelfWindow.IsVisible
            ? _shelfWindow.Top + (_shelfWindow.ActualHeight / 2.0)
            : 0;

        _isCollapsed = true;
        _viewModel.IsPeeking = false;
        _shelfWindow.Hide();
        _quickPreviewWindow?.Hide();

        if (!_edgeTabWindow.IsVisible)
        {
            _edgeTabWindow.Show();
        }

        _edgeTabWindow.DockToEdge(centerY > 0 ? centerY : null);
    }

    private void PeekShelfFromEdgeTab()
    {
        if (_shelfWindow is null || _edgeTabWindow is null || _viewModel is null)
        {
            return;
        }

        _autoCollapseAfterDropTimer?.Stop();
        _peekLeaveTimer?.Stop();
        double centerY = _edgeTabWindow.Top + (_edgeTabWindow.ActualHeight / 2.0);
        _viewModel.IsPeeking = true;
        _edgeTabWindow.Hide();

        if (!_shelfWindow.IsVisible)
        {
            _shelfWindow.Show();
        }

        _shelfWindow.DockToEdge(centerY);
    }

    private bool IsChildDialogOpen() =>
        _preferencesWindow is { IsVisible: true }
        || _mediaToolsWindow is { IsVisible: true }
        || _quickPreviewWindow is { IsVisible: true };

    private void HideAll()
    {
        _isCollapsed = false;
        _autoSummonedWhileEmpty = false;
        _autoHideEmptyTimer?.Stop();
        _autoCollapseAfterDropTimer?.Stop();
        _peekLeaveTimer?.Stop();
        if (_viewModel is not null)
        {
            _viewModel.IsPeeking = false;
        }

        _quickPreviewWindow?.Hide();
        _shelfWindow?.Hide();
        _edgeTabWindow?.Hide();
    }

    private void ApplyTheme(ThemePreference preference)
    {
        bool isDark = SystemThemeDetector.IsDarkMode(preference);
        var themeUri = new Uri(isDark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative);
        var controlsUri = new Uri("Themes/Controls.xaml", UriKind.Relative);

        Resources.MergedDictionaries.Clear();
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = themeUri });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = controlsUri });
    }

    private static void MigrateLegacyDropShelfDataIfNeeded()
    {
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string oldDir = Path.Combine(localAppData, "DropShelf");
            string newDir = Path.Combine(localAppData, "DropPad");
            if (!Directory.Exists(oldDir))
            {
                return;
            }

            Directory.CreateDirectory(newDir);

            // Preserve settings.json and pinned.json if DropPad doesn't have them yet.
            foreach (var fileName in new[] { "settings.json", "pinned.json" })
            {
                string src = Path.Combine(oldDir, fileName);
                string dst = Path.Combine(newDir, fileName);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    File.Copy(src, dst, overwrite: false);
                }
            }

            // Preserve downloaded ONNX background-removal models and durable Pinned files.
            foreach (var subDir in new[] { "Models", "Pinned" })
            {
                string srcDir = Path.Combine(oldDir, subDir);
                string dstDir = Path.Combine(newDir, subDir);
                if (!Directory.Exists(srcDir))
                {
                    continue;
                }

                Directory.CreateDirectory(dstDir);
                foreach (var srcFile in Directory.EnumerateFiles(srcDir))
                {
                    string dstFile = Path.Combine(dstDir, Path.GetFileName(srcFile));
                    if (!File.Exists(dstFile))
                    {
                        File.Copy(srcFile, dstFile, overwrite: false);
                    }
                }
            }
        }
        catch
        {
            // Non-fatal: fresh DropPad storage will be used.
        }
    }

    private static string? ReadRedirectedStdinIfPresent(string[] args)
    {
        if (!args.Any(a => a.Equals("--stdin", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        try
        {
            if (Console.IsInputRedirected)
            {
                using var reader = new StreamReader(Console.OpenStandardInput());
                var task = reader.ReadToEndAsync();
                if (task.Wait(TimeSpan.FromMilliseconds(500)))
                {
                    var text = task.Result;
                    return string.IsNullOrEmpty(text) ? null : text;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _clipboardExpiryTimer?.Stop();
        _clipboardStore?.ClearAll();
        _clipboardMonitor?.Dispose();
        _folderWatchService?.Dispose();
        _ipcBridge?.Dispose();
        _coordinator?.CancelCurrent();
        _bgRemovalService?.Dispose();
        _bgModelStore?.CleanupAbandonedPartFiles();
        _autoHideEmptyTimer?.Stop();
        _dragMonitor?.Dispose();
        _hotkeyManager?.Dispose();
        _trayService?.Dispose();
        _staging?.PurgeAll();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
