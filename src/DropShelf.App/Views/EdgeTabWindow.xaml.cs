using System.Windows;
using System.Windows.Input;
using DropShelf.App.ViewModels;
using DropShelf.Platform.Windows;

namespace DropShelf.App.Views;

public partial class EdgeTabWindow : Window
{
    private readonly MainShelfViewModel _viewModel;

    public EdgeTabWindow(MainShelfViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    public event EventHandler? PeekRequested;
    public event EventHandler? UncollapseRequested;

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
        FloatingWindowHelper.PositionAtScreenEdge(this, _viewModel.Settings.DockEdge, marginDip: 4.0, preferredCenterYDip: preferredCenterY);
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e) =>
        PeekRequested?.Invoke(this, EventArgs.Empty);

    private void Window_PreviewDragEnter(object sender, DragEventArgs e)
    {
        if (OleDragDropBridge.CanAcceptDrop(e.Data))
        {
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        UncollapseRequested?.Invoke(this, EventArgs.Empty);
}
