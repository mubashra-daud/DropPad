using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DropShelf.App.ViewModels;
using DropShelf.Core.Services;
using DropShelf.Media;
using DropShelf.Platform.Windows;
using Microsoft.Win32;

namespace DropShelf.App.Views;

public enum MediaToolsTab
{
    Convert,
    Compress,
    Pdf,
    RemoveBg
}

public sealed record SourceFileEntry(string FullPath)
{
    public string FileName => Path.GetFileName(FullPath);
    public string DisplayStem => Path.GetFileNameWithoutExtension(FullPath) is { Length: > 0 } stem ? stem : FileName;
    public string ExtensionBadge
    {
        get
        {
            string ext = Path.GetExtension(FullPath).TrimStart('.');
            return string.IsNullOrWhiteSpace(ext) ? "FILE" : ext.ToUpperInvariant();
        }
    }
}

public partial class MediaToolsWindow : Window
{
    private readonly MainShelfViewModel _viewModel;
    private readonly OperationCoordinator _coordinator;
    private readonly ImageProcessingService _imageService;
    private readonly PdfProcessingService _pdfService;
    private readonly LosslessCompressionService _compressionService;
    private readonly BackgroundModelStore _bgModelStore;
    private readonly BackgroundRemovalService _bgRemovalService;
    private readonly Action<IReadOnlyList<string>> _publishToShelf;

    private readonly ObservableCollection<SourceFileEntry> _sources = new();
    private ImageOutputFormat _selectedFormat = ImageOutputFormat.Png;
    private ImageResizeMode _selectedResizeMode = ImageResizeMode.Original;
    private CompressionEffort _selectedEffort = CompressionEffort.Medium;
    private BackgroundModelTier _selectedBgTier = BackgroundModelTier.Fast;
    private bool _isInitializing = true;
    private bool _isExpandedMaximized;
    private Rect _restoreBounds;

    public MediaToolsWindow(
        MainShelfViewModel viewModel,
        OperationCoordinator coordinator,
        ImageProcessingService imageService,
        PdfProcessingService pdfService,
        LosslessCompressionService compressionService,
        BackgroundModelStore bgModelStore,
        BackgroundRemovalService bgRemovalService,
        Action<IReadOnlyList<string>> publishToShelf)
    {
        _viewModel = viewModel;
        _coordinator = coordinator;
        _imageService = imageService;
        _pdfService = pdfService;
        _compressionService = compressionService;
        _bgModelStore = bgModelStore;
        _bgRemovalService = bgRemovalService;
        _publishToShelf = publishToShelf;

        InitializeComponent();
        SourcesListBox.ItemsSource = _sources;
        _isInitializing = false;
        UpdateBgModelStatusUi();

        _coordinator.RunningStateChanged += (_, running) => Dispatcher.Invoke(() => SetBusyState(running));
        _coordinator.ProgressChanged += (_, p) => Dispatcher.Invoke(() =>
        {
            if (p is not null)
            {
                ResultSummaryText.Text = $"{p.Title}: {p.Detail}";
            }
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var isDark = SystemThemeDetector.IsDarkMode(_viewModel.Settings.Theme);
        FloatingWindowHelper.ConfigureFloatingPanel(this, isDark, allowActivation: true);
    }

    public void RefreshBackdrop()
    {
        var isDark = SystemThemeDetector.IsDarkMode(_viewModel.Settings.Theme);
        FloatingWindowHelper.ApplyBackdrop(this, isDark);
    }

    public void OpenWithSources(IReadOnlyList<string> paths, MediaToolsTab tab)
    {
        _sources.Clear();
        foreach (var path in paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _sources.Add(new SourceFileEntry(path));
        }

        UpdateSourcesHeader();
        SelectTab(tab);

        Topmost = true;
        if (!IsVisible)
        {
            Show();
        }

        Activate();
        Focus();
    }

    private void SelectTab(MediaToolsTab tab)
    {
        ConvertPanel.Visibility = tab == MediaToolsTab.Convert ? Visibility.Visible : Visibility.Collapsed;
        CompressPanel.Visibility = tab == MediaToolsTab.Compress ? Visibility.Visible : Visibility.Collapsed;
        PdfPanel.Visibility = tab == MediaToolsTab.Pdf ? Visibility.Visible : Visibility.Collapsed;
        BgPanel.Visibility = tab == MediaToolsTab.RemoveBg ? Visibility.Visible : Visibility.Collapsed;

        ApplyActiveStyle(ConvertTabBtn, tab == MediaToolsTab.Convert);
        ApplyActiveStyle(CompressTabBtn, tab == MediaToolsTab.Compress);
        ApplyActiveStyle(PdfTabBtn, tab == MediaToolsTab.Pdf);
        ApplyActiveStyle(BgTabBtn, tab == MediaToolsTab.RemoveBg);
        UpdatePdfExtractHint();
    }

    private void UpdateSourcesHeader()
    {
        SourcesHeaderText.Text = $"FILES ({_sources.Count})";
        UpdatePdfExtractHint();
    }

    private void UpdatePdfExtractHint()
    {
        var selectedPdf = GetSelectedOrFirstPdf();
        if (selectedPdf is null)
        {
            ExtractPdfInfoText.Text = "Add or select a PDF above, then enter pages like 3, 1, 5-8.";
            return;
        }

        int? pages = PdfProcessingService.TryGetPageCount(selectedPdf);
        string name = Path.GetFileName(selectedPdf);
        ExtractPdfInfoText.Text = pages.HasValue
            ? $"{name} ({pages.Value} page{(pages.Value == 1 ? "" : "s")}) — e.g. 1, 3, 2-{Math.Min(pages.Value, 5)}"
            : $"{name} (locked or unreadable PDF)";
    }

    private string? GetSelectedOrFirstPdf()
    {
        if (SourcesListBox.SelectedItem is SourceFileEntry sel && PdfProcessingService.IsPdfFile(sel.FullPath))
        {
            return sel.FullPath;
        }

        return _sources.Select(s => s.FullPath).FirstOrDefault(PdfProcessingService.IsPdfFile);
    }

    private void SetBusyState(bool running)
    {
        CancelMediaBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        RunImageConvertBtn.IsEnabled = !running;
        RunLosslessBtn.IsEnabled = !running;
        DownloadBgModelBtn.IsEnabled = !running;
        RemoveBgModelBtn.IsEnabled = !running;
        RunBgRemovalBtn.IsEnabled = !running && _bgModelStore.IsInstalled(_selectedBgTier);
        MergePdfBtn.IsEnabled = !running;
        ExtractPdfBtn.IsEnabled = !running;
        ImagesToPdfBtn.IsEnabled = !running;
    }

    private void UpdateBgModelStatusUi()
    {
        var spec = BackgroundModelStore.GetSpec(_selectedBgTier);
        bool installed = _bgModelStore.IsInstalled(_selectedBgTier);

        ApplyActiveStyle(BgFastBtn, _selectedBgTier == BackgroundModelTier.Fast);
        ApplyActiveStyle(BgQualityBtn, _selectedBgTier == BackgroundModelTier.Quality);

        BgModelStatusText.Text = installed
            ? $"Installed • Ready ({ByteSizeFormatter.Format(spec.ExpectedBytes)})"
            : $"Not downloaded ({ByteSizeFormatter.Format(spec.ExpectedBytes)} • SHA-256 verified)";

        DownloadBgModelBtn.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        RemoveBgModelBtn.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        RunBgRemovalBtn.IsEnabled = installed && !_coordinator.IsRunning;
    }

    private void ApplyActiveStyle(Button button, bool isActive) =>
        button.Style = (Style)FindResource(isActive ? "AccentPillButtonStyle" : "PillButtonStyle");

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            if (_isExpandedMaximized) ToggleMaximize();
            DragMove();
        }
    }

    private void MediaMaxBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        if (!_isExpandedMaximized)
        {
            _restoreBounds = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            var area = FloatingWindowHelper.GetWorkAreaDipForWindow(this);
            SizeToContent = SizeToContent.Manual;
            Left = area.Left + 12;
            Top = area.Top + 12;
            Width = Math.Max(MinWidth, area.Width - 24);
            Height = Math.Max(MinHeight, area.Height - 24);
            _isExpandedMaximized = true;
            MediaMaxBtn.Content = "\uE923";
        }
        else
        {
            Width = Math.Max(MinWidth, _restoreBounds.Width);
            Height = Math.Max(MinHeight, _restoreBounds.Height);
            Left = _restoreBounds.Left;
            Top = _restoreBounds.Top;
            SizeToContent = SizeToContent.Height;
            _isExpandedMaximized = false;
            MediaMaxBtn.Content = "\uE922";
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Hide();
    private void CancelMediaBtn_Click(object sender, RoutedEventArgs e) => _coordinator.CancelCurrent();

    private void TabBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<MediaToolsTab>(tag, out var tab))
        {
            SelectTab(tab);
        }
    }

    private void AddFilesBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Add Images or PDFs",
            Filter = "Images & PDFs|*.png;*.jpg;*.jpeg;*.jfif;*.webp;*.avif;*.heic;*.heif;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.pdf|All files|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            foreach (var file in dialog.FileNames)
            {
                if (!_sources.Any(s => s.FullPath.Equals(file, StringComparison.OrdinalIgnoreCase)))
                {
                    _sources.Add(new SourceFileEntry(file));
                }
            }

            UpdateSourcesHeader();
        }
    }

    private void MoveUpBtn_Click(object sender, RoutedEventArgs e)
    {
        int idx = SourcesListBox.SelectedIndex;
        if (idx > 0)
        {
            _sources.Move(idx, idx - 1);
            SourcesListBox.SelectedIndex = idx - 1;
        }
    }

    private void MoveDownBtn_Click(object sender, RoutedEventArgs e)
    {
        int idx = SourcesListBox.SelectedIndex;
        if (idx >= 0 && idx < _sources.Count - 1)
        {
            _sources.Move(idx, idx + 1);
            SourcesListBox.SelectedIndex = idx + 1;
        }
    }

    private void RemoveSourceBtn_Click(object sender, RoutedEventArgs e)
    {
        int idx = SourcesListBox.SelectedIndex;
        if (idx >= 0)
        {
            _sources.RemoveAt(idx);
            UpdateSourcesHeader();
        }
    }

    private void SourcesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePdfExtractHint();

    private void FormatBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<ImageOutputFormat>(tag, out var fmt))
        {
            _selectedFormat = fmt;
            ApplyActiveStyle(FmtPngBtn, fmt == ImageOutputFormat.Png);
            ApplyActiveStyle(FmtJpgBtn, fmt == ImageOutputFormat.Jpeg);
            ApplyActiveStyle(FmtWebpBtn, fmt == ImageOutputFormat.Webp);
            ApplyActiveStyle(FmtBmpBtn, fmt == ImageOutputFormat.Bmp);
            ApplyActiveStyle(FmtGifBtn, fmt == ImageOutputFormat.Gif);

            QualityRow.Visibility = fmt is ImageOutputFormat.Jpeg or ImageOutputFormat.Webp
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void QualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || QualityValueText is null) return;
        QualityValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private void ResizeModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<ImageResizeMode>(tag, out var mode))
        {
            _selectedResizeMode = mode;
            ApplyActiveStyle(ResizeOrigBtn, mode == ImageResizeMode.Original);
            ApplyActiveStyle(ResizeBoxBtn, mode == ImageResizeMode.BoundingBox);
            ApplyActiveStyle(ResizePctBtn, mode == ImageResizeMode.Percentage);

            BoundingBoxInputs.Visibility = mode == ImageResizeMode.BoundingBox ? Visibility.Visible : Visibility.Collapsed;
            PercentageInputs.Visibility = mode == ImageResizeMode.Percentage ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void EffortBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<CompressionEffort>(tag, out var eff))
        {
            _selectedEffort = eff;
            ApplyActiveStyle(ImgEffLowBtn, eff == CompressionEffort.Low);
            ApplyActiveStyle(ImgEffMedBtn, eff == CompressionEffort.Medium);
            ApplyActiveStyle(ImgEffStrongBtn, eff == CompressionEffort.Strong);
        }
    }

    private void BgTierBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<BackgroundModelTier>(tag, out var tier))
        {
            _selectedBgTier = tier;
            UpdateBgModelStatusUi();
        }
    }

    private async void DownloadBgModelBtn_Click(object sender, RoutedEventArgs e)
    {
        var tier = _selectedBgTier;
        var spec = BackgroundModelStore.GetSpec(tier);

        var outcome = await _coordinator.RunAsync(
            $"Downloading {spec.DisplayName}",
            (progress, ct) => _bgModelStore.DownloadModelAsync(tier, progress, ct));

        UpdateBgModelStatusUi();
        ResultSummaryText.Text = outcome.Summary;
    }

    private void RemoveBgModelBtn_Click(object sender, RoutedEventArgs e)
    {
        var tier = _selectedBgTier;
        _bgRemovalService.UnloadSessionIfMatching(tier);
        _bgModelStore.RemoveModel(tier);
        UpdateBgModelStatusUi();
        ResultSummaryText.Text = $"Removed {BackgroundModelStore.GetSpec(tier).DisplayName}.";
    }

    private async void RunBgRemovalBtn_Click(object sender, RoutedEventArgs e)
    {
        var images = _sources.Select(s => s.FullPath).Where(ImageProcessingService.IsSupportedImageFile).ToList();
        if (images.Count == 0)
        {
            ResultSummaryText.Text = FormatMissingImageMessage();
            return;
        }

        var tier = _selectedBgTier;
        var outcome = await _coordinator.RunAsync(
            "Removing Background",
            (progress, ct) => _bgRemovalService.RemoveBackgroundAsync(images, tier, progress, ct));

        PublishOutcome(outcome);
    }

    private async void RunImageConvertBtn_Click(object sender, RoutedEventArgs e)
    {
        var images = _sources.Select(s => s.FullPath).Where(ImageProcessingService.IsSupportedImageFile).ToList();
        if (images.Count == 0)
        {
            ResultSummaryText.Text = FormatMissingImageMessage();
            return;
        }

        int? maxW = int.TryParse(MaxWidthBox.Text, out int w) && w > 0 ? w : null;
        int? maxH = int.TryParse(MaxHeightBox.Text, out int h) && h > 0 ? h : null;
        double pct = double.TryParse(PercentBox.Text, out double p) && p > 0 ? p : 100.0;

        var options = new ImageEditOptions
        {
            OutputFormat = _selectedFormat,
            LossyQuality = (int)Math.Round(QualitySlider.Value),
            ResizeMode = _selectedResizeMode,
            MaxWidth = maxW,
            MaxHeight = maxH,
            Percentage = pct,
            AllowEnlargement = AllowEnlargeCheck.IsChecked == true,
            KeepIdentifyingMetadata = KeepMetadataCheck.IsChecked == true,
            FlattenTransparency = FlattenAlphaCheck.IsChecked == true,
            FlattenAnimatedFrames = FlattenAnimCheck.IsChecked == true
        };

        var outcome = await _coordinator.RunAsync(
            "Processing Images",
            (progress, ct) => _imageService.ProcessImagesAsync(images, options, progress, ct));

        PublishOutcome(outcome);
    }

    private async void RunLosslessBtn_Click(object sender, RoutedEventArgs e)
    {
        var targets = _sources.Select(s => s.FullPath).Where(LosslessCompressionService.IsCompatibleFile).ToList();
        if (targets.Count == 0)
        {
            ResultSummaryText.Text = "Add PNG, JPEG, or PDF files for lossless compression.";
            return;
        }

        LosslessCompressionBatchResult? batch = null;
        var outcome = await _coordinator.RunAsync("Lossless Compression", async (progress, ct) =>
        {
            batch = await _compressionService.CompressFilesAsync(targets, _selectedEffort, progress, ct);
            return batch.Outcome;
        });

        PublishOutcome(outcome);

        if (batch is { FileResults.Count: > 0 })
        {
            var details = string.Join("  |  ", batch.FileResults.Take(2)
                .Select(r => $"{Path.GetFileName(r.SourcePath)}: {r.Message}"));
            ResultSummaryText.Text = $"{outcome.Summary} — {details}";
        }
    }

    private async void MergePdfBtn_Click(object sender, RoutedEventArgs e)
    {
        var pdfs = _sources.Select(s => s.FullPath).Where(PdfProcessingService.IsPdfFile).ToList();
        var outcome = await _coordinator.RunAsync(
            "Merging PDFs",
            (progress, ct) => _pdfService.MergePdfsAsync(pdfs, progress, ct));

        PublishOutcome(outcome);
    }

    private async void ExtractPdfBtn_Click(object sender, RoutedEventArgs e)
    {
        var pdf = GetSelectedOrFirstPdf();
        if (pdf is null)
        {
            ResultSummaryText.Text = "Add or select a PDF file first.";
            return;
        }

        string range = PageRangeBox.Text;
        var outcome = await _coordinator.RunAsync(
            "Extracting PDF Pages",
            (progress, ct) => _pdfService.ExtractPagesAsync(pdf, range, progress, ct));

        PublishOutcome(outcome);
    }

    private async void ImagesToPdfBtn_Click(object sender, RoutedEventArgs e)
    {
        var images = _sources.Select(s => s.FullPath).Where(ImageProcessingService.IsSupportedImageFile).ToList();
        if (images.Count == 0)
        {
            ResultSummaryText.Text = FormatMissingImageMessage();
            return;
        }

        var outcome = await _coordinator.RunAsync(
            "Creating PDF from Images",
            (progress, ct) => _pdfService.ImagesToPdfAsync(images, progress, ct));

        PublishOutcome(outcome);
    }

    private string FormatMissingImageMessage()
    {
        if (_sources.Count == 0)
        {
            return "Add at least one image file first.";
        }

        var exts = _sources
            .Select(s => Path.GetExtension(s.FullPath))
            .Select(ext => string.IsNullOrWhiteSpace(ext) ? "(no extension)" : ext.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3);
        return $"No supported image found ({string.Join(", ", exts)}). Supported: PNG, JPG, JFIF, WebP, AVIF, HEIC, BMP, GIF, TIFF, ICO.";
    }

    private void PublishOutcome(OperationOutcome outcome)
    {
        if (outcome.GeneratedStagedPaths is { Count: > 0 } generated)
        {
            _publishToShelf(generated);
        }

        ResultSummaryText.Text = outcome.Summary;
    }
}
