using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DropShelf.Platform.Windows;

namespace DropShelf.App.Views;

public partial class ScreenCaptureOverlayWindow : Window
{
    private readonly VirtualScreenSnapshot _snapshot;
    private Point _startPoint;
    private bool _isDragging;

    public ScreenCaptureOverlayWindow(VirtualScreenSnapshot snapshot)
    {
        _snapshot = snapshot;
        InitializeComponent();

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        BackdropImage.Source = snapshot.PreviewSource;
        Loaded += (_, _) =>
        {
            UpdateScrim(Rect.Empty);
            Activate();
            Focus();
        };
    }

    public Rect? SelectedNormalizedRect { get; private set; }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SelectedNormalizedRect = null;
            DialogResult = false;
            Close();
        }
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        SelectedNormalizedRect = null;
        DialogResult = false;
        Close();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startPoint = e.GetPosition(OverlayCanvas);
        _isDragging = true;
        HintPill.Visibility = Visibility.Collapsed;
        CaptureMouse();
        UpdateSelection(_startPoint);
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        UpdateSelection(e.GetPosition(OverlayCanvas));
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ReleaseMouseCapture();

        var end = e.GetPosition(OverlayCanvas);
        var rect = ComputeSelectionRect(_startPoint, end);
        if (rect.Width >= 6 && rect.Height >= 6 && ActualWidth > 0 && ActualHeight > 0)
        {
            SelectedNormalizedRect = new Rect(
                Math.Clamp(rect.X / ActualWidth, 0, 1),
                Math.Clamp(rect.Y / ActualHeight, 0, 1),
                Math.Clamp(rect.Width / ActualWidth, 0, 1),
                Math.Clamp(rect.Height / ActualHeight, 0, 1));
            DialogResult = true;
        }
        else
        {
            SelectedNormalizedRect = null;
            DialogResult = false;
        }

        Close();
    }

    private void UpdateSelection(Point current)
    {
        var rect = ComputeSelectionRect(_startPoint, current);
        UpdateScrim(rect);

        if (rect.Width < 2 || rect.Height < 2)
        {
            SelectionBorder.Visibility = Visibility.Collapsed;
            DimensionBadge.Visibility = Visibility.Collapsed;
            return;
        }

        SelectionBorder.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionBorder, rect.X);
        Canvas.SetTop(SelectionBorder, rect.Y);
        SelectionBorder.Width = rect.Width;
        SelectionBorder.Height = rect.Height;

        int pxW = ActualWidth > 0 ? Math.Max(1, (int)Math.Round(rect.Width / ActualWidth * _snapshot.FullBitmap.Width)) : 0;
        int pxH = ActualHeight > 0 ? Math.Max(1, (int)Math.Round(rect.Height / ActualHeight * _snapshot.FullBitmap.Height)) : 0;
        DimensionText.Text = $"{pxW} × {pxH}";
        DimensionBadge.Visibility = Visibility.Visible;

        double badgeLeft = Math.Min(rect.X, Math.Max(0, ActualWidth - 90));
        double badgeTop = rect.Y >= 30 ? rect.Y - 26 : rect.Bottom + 6;
        Canvas.SetLeft(DimensionBadge, badgeLeft);
        Canvas.SetTop(DimensionBadge, badgeTop);
    }

    private void UpdateScrim(Rect hole)
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        var full = new RectangleGeometry(new Rect(0, 0, w, h));

        if (hole.IsEmpty || hole.Width < 2 || hole.Height < 2)
        {
            ScrimPath.Data = full;
            return;
        }

        ScrimPath.Data = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            full,
            new RectangleGeometry(hole));
    }

    private static Rect ComputeSelectionRect(Point a, Point b) =>
        new(
            Math.Min(a.X, b.X),
            Math.Min(a.Y, b.Y),
            Math.Abs(b.X - a.X),
            Math.Abs(b.Y - a.Y));
}
