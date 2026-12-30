using System.Windows;
using System.Windows.Interop;
using DropShelf.Platform.Windows.Native;

namespace DropShelf.Platform.Windows;

public sealed class GlobalHotkeyManager : IDisposable
{
    private const int HotkeyIdToggle = 0xD501;
    private const int HotkeyIdCapture = 0xD502;
    private const uint VkY = 0x59;
    private const uint VkS = 0x53;

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _toggleRegistered;
    private bool _captureRegistered;

    public event EventHandler? HotkeyPressed;
    public event EventHandler? CaptureScreenshotPressed;

    /// <summary>
    /// Registers global hotkeys on the given window handle:
    /// Ctrl + Shift + Y (toggle shelf) and Ctrl + Alt + S (capture screenshot to shelf).
    /// </summary>
    public bool RegisterToggleShelfHotkey(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        Unregister();

        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);

        uint toggleMods = Win32Methods.MOD_CONTROL | Win32Methods.MOD_SHIFT | Win32Methods.MOD_NOREPEAT;
        _toggleRegistered = Win32Methods.RegisterHotKey(hwnd, HotkeyIdToggle, toggleMods, VkY);

        uint captureMods = Win32Methods.MOD_CONTROL | Win32Methods.MOD_ALT | Win32Methods.MOD_NOREPEAT;
        _captureRegistered = Win32Methods.RegisterHotKey(hwnd, HotkeyIdCapture, captureMods, VkS);

        return _toggleRegistered;
    }

    public void Unregister()
    {
        if (_hwnd != IntPtr.Zero)
        {
            if (_toggleRegistered)
            {
                Win32Methods.UnregisterHotKey(_hwnd, HotkeyIdToggle);
                _toggleRegistered = false;
            }

            if (_captureRegistered)
            {
                Win32Methods.UnregisterHotKey(_hwnd, HotkeyIdCapture);
                _captureRegistered = false;
            }
        }

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _hwnd = IntPtr.Zero;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Methods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdToggle)
            {
                handled = true;
                HotkeyPressed?.Invoke(this, EventArgs.Empty);
            }
            else if (id == HotkeyIdCapture)
            {
                handled = true;
                CaptureScreenshotPressed?.Invoke(this, EventArgs.Empty);
            }
        }

        return IntPtr.Zero;
    }

    public void Dispose() => Unregister();
}
