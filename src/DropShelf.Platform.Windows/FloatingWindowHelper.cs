using System.Windows;
using System.Windows.Interop;
using DropShelf.Core.Models;
using DropShelf.Platform.Windows.Native;
using Screen = System.Windows.Forms.Screen;

namespace DropShelf.Platform.Windows;

public static class FloatingWindowHelper
{
    /// <summary>
    /// Configures a WPF window as a non-activating, always-on-top floating tool window
    /// that stays out of Alt+Tab and applies Windows 11 rounded corners + Acrylic glass.
    /// </summary>
    public static void ConfigureFloatingPanel(Window window, bool isDarkTheme, bool allowActivation = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var exStyle = Win32Methods.GetWindowLongPtr(hwnd, Win32Methods.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Methods.WS_EX_TOOLWINDOW | Win32Methods.WS_EX_TOPMOST;
        if (!allowActivation)
        {
            exStyle |= Win32Methods.WS_EX_NOACTIVATE;
        }

        Win32Methods.SetWindowLongPtr(hwnd, Win32Methods.GWL_EXSTYLE, new IntPtr(exStyle));

        ApplyBackdrop(hwnd, isDarkTheme);

        if (!allowActivation && HwndSource.FromHwnd(hwnd) is { } source)
        {
            source.AddHook(NoActivateWndProc);
        }
    }

    public static void ApplyBackdrop(Window window, bool isDarkTheme)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ApplyBackdrop(hwnd, isDarkTheme);
        }
    }

    public static void ApplyBackdrop(IntPtr hwnd, bool isDarkTheme)
    {
        int darkFlag = isDarkTheme ? 1 : 0;
        _ = Win32Methods.DwmSetWindowAttribute(
            hwnd,
            Win32Methods.DWMWA_USE_IMMERSIVE_DARK_MODE,
            ref darkFlag,
            sizeof(int));

        int cornerPreference = Win32Methods.DWMWCP_ROUND;
        _ = Win32Methods.DwmSetWindowAttribute(
            hwnd,
            Win32Methods.DWMWA_WINDOW_CORNER_PREFERENCE,
            ref cornerPreference,
            sizeof(int));

        int backdrop = Win32Methods.DWMSBT_TRANSIENTWINDOW; // Acrylic
        _ = Win32Methods.DwmSetWindowAttribute(
            hwnd,
            Win32Methods.DWMWA_SYSTEMBACKDROP_TYPE,
            ref backdrop,
            sizeof(int));
    }

    /// <summary>
    /// Positions a floating window docked to the specified edge of the monitor currently containing the cursor,
    /// converting physical pixels to WPF DIPs cleanly for mixed-DPI setups.
    /// </summary>
    public static void PositionAtScreenEdge(Window window, DockEdge edge, double marginDip = 12.0, double? preferredCenterYDip = null)
    {
        Win32Methods.GetCursorPos(out var cursor);
        var screen = Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y));
        var workArea = screen.WorkingArea;

        var (scaleX, scaleY) = GetDpiScale(window);
        double areaLeft = workArea.Left / scaleX;
        double areaTop = workArea.Top / scaleY;
        double areaWidth = workArea.Width / scaleX;
        double areaHeight = workArea.Height / scaleY;

        double winWidth = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        double winHeight = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        if (double.IsNaN(winWidth) || winWidth <= 0) winWidth = 310;
        if (double.IsNaN(winHeight) || winHeight <= 0) winHeight = 420;

        double targetLeft = edge == DockEdge.Right
            ? areaLeft + areaWidth - winWidth - marginDip
            : areaLeft + marginDip;

        double centerY = preferredCenterYDip ?? (areaTop + areaHeight / 2.0);
        double targetTop = centerY - (winHeight / 2.0);
        targetTop = Math.Clamp(targetTop, areaTop + marginDip, Math.Max(areaTop + marginDip, areaTop + areaHeight - winHeight - marginDip));

        window.Left = targetLeft;
        window.Top = targetTop;
    }

    public static void PositionBesideWindow(Window popup, Window anchor, DockEdge edge, double gapDip = 12.0)
    {
        var (scaleX, scaleY) = GetDpiScale(popup);
        int centerPxX = (int)((anchor.Left + anchor.ActualWidth / 2.0) * scaleX);
        int centerPxY = (int)((anchor.Top + anchor.ActualHeight / 2.0) * scaleY);
        var screen = Screen.FromPoint(new System.Drawing.Point(centerPxX, centerPxY));

        double areaLeft = screen.WorkingArea.Left / scaleX;
        double areaTop = screen.WorkingArea.Top / scaleY;
        double areaRight = (screen.WorkingArea.Left + screen.WorkingArea.Width) / scaleX;
        double areaBottom = (screen.WorkingArea.Top + screen.WorkingArea.Height) / scaleY;

        double popupWidth = popup.ActualWidth > 0 ? popup.ActualWidth : popup.Width;
        double popupHeight = popup.ActualHeight > 0 ? popup.ActualHeight : 320;

        double left = edge == DockEdge.Right
            ? anchor.Left - popupWidth - gapDip
            : anchor.Left + anchor.ActualWidth + gapDip;

        double top = anchor.Top;

        popup.Left = Math.Clamp(left, areaLeft + 8, Math.Max(areaLeft + 8, areaRight - popupWidth - 8));
        popup.Top = Math.Clamp(top, areaTop + 8, Math.Max(areaTop + 8, areaBottom - popupHeight - 8));
    }

    public static Rect GetWorkAreaDipForWindow(Window window)
    {
        var (scaleX, scaleY) = GetDpiScale(window);
        int cx = (int)((window.Left + (window.ActualWidth > 0 ? window.ActualWidth : window.Width) / 2.0) * scaleX);
        int cy = (int)((window.Top + (window.ActualHeight > 0 ? window.ActualHeight : window.Height) / 2.0) * scaleY);
        var screen = Screen.FromPoint(new System.Drawing.Point(cx, cy));
        var area = screen.WorkingArea;
        return new Rect(
            area.Left / scaleX,
            area.Top / scaleY,
            area.Width / scaleX,
            area.Height / scaleY);
    }

    public static (double ScaleX, double ScaleY) GetDpiScale(Window window)
    {
        var source = PresentationSource.FromVisual(window);
        if (source?.CompositionTarget is not null)
        {
            var m = source.CompositionTarget.TransformToDevice;
            return (m.M11, m.M22);
        }

        return (1.0, 1.0);
    }

    private static IntPtr NoActivateWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Methods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32Methods.MA_NOACTIVATE);
        }

        return IntPtr.Zero;
    }
}
