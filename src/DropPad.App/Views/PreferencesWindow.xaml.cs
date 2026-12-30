using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DropPad.App.ViewModels;
using DropPad.Core.Models;
using DropPad.Platform.Windows;

namespace DropPad.App.Views;

public partial class PreferencesWindow : Window
{
    private readonly MainShelfViewModel _viewModel;
    private bool _isInitializing = true;

    public PreferencesWindow(MainShelfViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        SyncControlsFromSettings();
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
        SyncControlsFromSettings();
    }

    private void SyncControlsFromSettings()
    {
        _isInitializing = true;
        try
        {
            var s = _viewModel.Settings;
            OpacitySlider.Value = s.BackdropOpacity;
            OpacityValueText.Text = $"{(int)Math.Round(s.BackdropOpacity * 100)}%";
            AutoSummonCheck.IsChecked = s.AutoSummonOnDrag;
            RequireShakeCheck.IsChecked = s.RequireShakeToSummon;
            AutoHideAfterDropCheck.IsChecked = s.AutoHideAfterDrop;
            SoundEnabledCheck.IsChecked = s.SoundEnabled;
            ShowDockCheck.IsChecked = s.ShowActionGrid;
            AutoCatchScreenshotsCheck.IsChecked = s.AutoCatchScreenshots;
            AutoCatchDownloadsCheck.IsChecked = s.AutoCatchDownloads;

            ClipboardEnabledCheck.IsChecked = s.ClipboardHistoryEnabled;
            ApplyActiveStyle(Exp5mBtn, s.ClipboardExpiryMinutes <= 5);
            ApplyActiveStyle(Exp15mBtn, s.ClipboardExpiryMinutes is > 5 and <= 15);
            ApplyActiveStyle(Exp1hBtn, s.ClipboardExpiryMinutes is > 15 and <= 60);
            ApplyActiveStyle(Exp4hBtn, s.ClipboardExpiryMinutes is > 60 and <= 240);
            ApplyActiveStyle(Exp24hBtn, s.ClipboardExpiryMinutes > 240);

            ExplorerMenuCheck.IsChecked = WindowsIntegrationManager.IsExplorerContextMenuInstalled();
            CliCheck.IsChecked = WindowsIntegrationManager.IsCliInstalled();
            UrlSchemeCheck.IsChecked = WindowsIntegrationManager.IsUrlSchemeInstalled();
            LaunchAtLoginCheck.IsChecked = StartupManager.IsLaunchAtLoginEnabled() || s.LaunchAtLogin;

            ApplyActiveStyle(ThemeAutoBtn, s.Theme == ThemePreference.Auto);
            ApplyActiveStyle(ThemeDarkBtn, s.Theme == ThemePreference.Dark);
            ApplyActiveStyle(ThemeLightBtn, s.Theme == ThemePreference.Light);

            ApplyActiveStyle(DockLeftBtn, s.DockEdge == DockEdge.Left);
            ApplyActiveStyle(DockRightBtn, s.DockEdge == DockEdge.Right);

            ApplyActiveStyle(ModeCopyBtn, s.TransferMode == TransferMode.Copy);
            ApplyActiveStyle(ModeCutBtn, s.TransferMode == TransferMode.Cut);
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private void ApplyActiveStyle(Button button, bool isActive)
    {
        button.Style = (Style)FindResource(isActive ? "AccentPillButtonStyle" : "PillButtonStyle");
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
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void ThemeAutoBtn_Click(object sender, RoutedEventArgs e) { _viewModel.SetTheme(ThemePreference.Auto); SyncControlsFromSettings(); }
    private void ThemeDarkBtn_Click(object sender, RoutedEventArgs e) { _viewModel.SetTheme(ThemePreference.Dark); SyncControlsFromSettings(); }
    private void ThemeLightBtn_Click(object sender, RoutedEventArgs e) { _viewModel.SetTheme(ThemePreference.Light); SyncControlsFromSettings(); }

    private void DockLeftBtn_Click(object sender, RoutedEventArgs e) { _viewModel.SetDockEdge(DockEdge.Left); SyncControlsFromSettings(); }
    private void DockRightBtn_Click(object sender, RoutedEventArgs e) { _viewModel.SetDockEdge(DockEdge.Right); SyncControlsFromSettings(); }

    private void ModeCopyBtn_Click(object sender, RoutedEventArgs e) { _viewModel.SetTransferMode(TransferMode.Copy); SyncControlsFromSettings(); }
    private void ModeCutBtn_Click(object sender, RoutedEventArgs e) { _viewModel.SetTransferMode(TransferMode.Cut); SyncControlsFromSettings(); }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || OpacityValueText is null || _viewModel is null)
        {
            return;
        }

        double rounded = Math.Round(e.NewValue, 2);
        OpacityValueText.Text = $"{(int)Math.Round(rounded * 100)}%";
        _viewModel.SetBackdropOpacity(rounded);
    }

    private void BehaviorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        _viewModel.SetBehaviorSettings(
            autoSummonOnDrag: AutoSummonCheck.IsChecked == true,
            requireShakeToSummon: RequireShakeCheck.IsChecked == true,
            soundEnabled: SoundEnabledCheck.IsChecked == true,
            autoHideAfterDrop: AutoHideAfterDropCheck.IsChecked == true);
    }

    private void ShowDockCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        if (_viewModel.ShowActionGrid != (ShowDockCheck.IsChecked == true))
        {
            _viewModel.ToggleActionGrid();
        }
    }

    private void AutoCatchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        _viewModel.SetAutoCatchSettings(
            screenshots: AutoCatchScreenshotsCheck.IsChecked == true,
            downloads: AutoCatchDownloadsCheck.IsChecked == true);
    }

    private void ClipboardCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _viewModel.SetClipboardSettings(
            enabled: ClipboardEnabledCheck.IsChecked == true,
            expiryMinutes: _viewModel.Settings.ClipboardExpiryMinutes);
    }

    private void ClipboardExpiryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && int.TryParse(raw, out int minutes))
        {
            _viewModel.SetClipboardSettings(_viewModel.Settings.ClipboardHistoryEnabled, minutes);
            SyncControlsFromSettings();
        }
    }

    private void ExplorerMenuCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool ok = WindowsIntegrationManager.SetExplorerContextMenu(ExplorerMenuCheck.IsChecked == true);
        _viewModel.ShowStatus(ok
            ? (ExplorerMenuCheck.IsChecked == true ? "Added 'Send to DropPad' to Explorer" : "Removed Explorer context menu")
            : "Could not update Explorer context menu");
    }

    private void CliCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool ok = WindowsIntegrationManager.SetCliInstalled(CliCheck.IsChecked == true);
        _viewModel.ShowStatus(ok
            ? (CliCheck.IsChecked == true ? "Installed `droppad` CLI (reopen terminal to use)" : "Removed `droppad` CLI")
            : "Could not update CLI installation");
    }

    private void UrlSchemeCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool ok = WindowsIntegrationManager.SetUrlScheme(UrlSchemeCheck.IsChecked == true);
        _viewModel.ShowStatus(ok
            ? (UrlSchemeCheck.IsChecked == true ? "Registered droppad:// protocol" : "Unregistered droppad:// protocol")
            : "Could not update URL protocol");
    }

    private void LaunchAtLoginCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool enable = LaunchAtLoginCheck.IsChecked == true;
        StartupManager.SetLaunchAtLogin(enable);
        _viewModel.SetLaunchAtLogin(enable);
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Hide();
}
