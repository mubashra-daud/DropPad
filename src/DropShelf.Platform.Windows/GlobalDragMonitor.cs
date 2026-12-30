using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using DropShelf.Core.Services;
using DropShelf.Platform.Windows.Native;

namespace DropShelf.Platform.Windows;

public sealed record DragSummonEventArgs(int ScreenX, int ScreenY, bool TriggeredByShake);

/// <summary>
/// Permissionless global drag-and-shake monitor using WH_MOUSE_LL.
/// Detects active Windows OLE/Shell file drags (SysDragImage / drag capture) and deliberate mouse shakes
/// while filtering out ordinary window moves, resizes, and drags originating from DropShelf itself.
/// </summary>
public sealed class GlobalDragMonitor : IDisposable
{
    private const double MinAutoSummonDistancePx = 18.0;

    private readonly Dispatcher _dispatcher;
    private readonly ShakeDetector _shakeDetector = new();
    private readonly Win32Methods.LowLevelMouseProc _hookCallback;
    private readonly uint _currentProcessId = (uint)Environment.ProcessId;

    private IntPtr _hookHandle;
    private bool _isLeftButtonDown;
    private bool _startedInsideSelf;
    private bool _isWindowMoveOrResize;
    private bool _summonedDuringCurrentDrag;

    private int _downX;
    private int _downY;
    private IntPtr _downForegroundHwnd;
    private Win32Methods.RECT _downForegroundRect;
    private long _lastProbeTickMs;

    public GlobalDragMonitor(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _hookCallback = HookProc;
    }

    public bool AutoSummonOnDrag { get; set; } = true;
    public bool RequireShakeToSummon { get; set; } = false;

    public event EventHandler<DragSummonEventArgs>? SummonRequested;
    public event EventHandler? DragEnded;

    public void Start()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            return;
        }

        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule;
        var moduleHandle = Win32Methods.GetModuleHandle(module?.ModuleName);
        _hookHandle = Win32Methods.SetWindowsHookEx(Win32Methods.WH_MOUSE_LL, _hookCallback, moduleHandle, 0);
    }

    public void Stop()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            Win32Methods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }

        ResetDragState();
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<Win32Methods.MSLLHOOKSTRUCT>(lParam);

            switch (msg)
            {
                case Win32Methods.WM_LBUTTONDOWN:
                    OnLeftButtonDown(info.pt.X, info.pt.Y);
                    break;

                case Win32Methods.WM_MOUSEMOVE:
                    if (_isLeftButtonDown)
                    {
                        OnDragMouseMove(info.pt.X, info.pt.Y, info.time);
                    }
                    break;

                case Win32Methods.WM_LBUTTONUP:
                    if (_isLeftButtonDown)
                    {
                        bool wasSummoned = _summonedDuringCurrentDrag;
                        ResetDragState();
                        if (wasSummoned)
                        {
                            _dispatcher.BeginInvoke(() => DragEnded?.Invoke(this, EventArgs.Empty));
                        }
                    }
                    break;
            }
        }

        return Win32Methods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void OnLeftButtonDown(int x, int y)
    {
        _isLeftButtonDown = true;
        _downX = x;
        _downY = y;
        _isWindowMoveOrResize = false;
        _summonedDuringCurrentDrag = false;
        _lastProbeTickMs = 0;
        _shakeDetector.Reset();

        _startedInsideSelf = IsPointInsideCurrentProcess(x, y);
        _downForegroundHwnd = Win32Methods.GetForegroundWindow();
        if (_downForegroundHwnd != IntPtr.Zero)
        {
            Win32Methods.GetWindowRect(_downForegroundHwnd, out _downForegroundRect);
        }
    }

    private void OnDragMouseMove(int x, int y, uint timeMs)
    {
        if (_startedInsideSelf || _summonedDuringCurrentDrag || _isWindowMoveOrResize)
        {
            return;
        }

        if (!AutoSummonOnDrag && !RequireShakeToSummon)
        {
            return;
        }

        double dx = x - _downX;
        double dy = y - _downY;
        double distSq = dx * dx + dy * dy;

        if (distSq < MinAutoSummonDistancePx * MinAutoSummonDistancePx)
        {
            return;
        }

        // Throttle Win32 window/OLE probes to ~30 Hz so WH_MOUSE_LL remains sub-millisecond.
        long now = Environment.TickCount64;
        if (now - _lastProbeTickMs >= 30)
        {
            _lastProbeTickMs = now;
            if (IsMovingOrResizingWindow())
            {
                _isWindowMoveOrResize = true;
                return;
            }

            if (AutoSummonOnDrag && !RequireShakeToSummon && IsOleOrShellDragActive())
            {
                TriggerSummon(x, y, triggeredByShake: false);
                return;
            }
        }

        // Shake detection works both in Shake-Only mode and as a fallback in Auto-Summon mode
        // (for non-Explorer apps that don't expose SysDragImage).
        if (_shakeDetector.AddSample(x, y, timeMs))
        {
            if (!IsMovingOrResizingWindow())
            {
                // In Shake-Only mode, require either an active OLE drag or deliberate shake outside a window drag.
                TriggerSummon(x, y, triggeredByShake: true);
            }
        }
    }

    private void TriggerSummon(int x, int y, bool triggeredByShake)
    {
        _summonedDuringCurrentDrag = true;
        _dispatcher.BeginInvoke(() => SummonRequested?.Invoke(this, new DragSummonEventArgs(x, y, triggeredByShake)));
    }

    private bool IsPointInsideCurrentProcess(int x, int y)
    {
        var hwnd = Win32Methods.WindowFromPoint(new Win32Methods.POINT { X = x, Y = y });
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var root = Win32Methods.GetAncestor(hwnd, Win32Methods.GA_ROOT);
        var target = root != IntPtr.Zero ? root : hwnd;
        Win32Methods.GetWindowThreadProcessId(target, out uint pid);
        return pid == _currentProcessId;
    }

    private bool IsMovingOrResizingWindow()
    {
        var fg = Win32Methods.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            uint tid = Win32Methods.GetWindowThreadProcessId(fg, out _);
            var gui = new Win32Methods.GUITHREADINFO
            {
                cbSize = (uint)Marshal.SizeOf<Win32Methods.GUITHREADINFO>()
            };

            if (Win32Methods.GetGUIThreadInfo(tid, ref gui))
            {
                if ((gui.flags & Win32Methods.GUI_INMOVESIZE) != 0 || gui.hwndMoveSize != IntPtr.Zero)
                {
                    return true;
                }
            }

            if (fg == _downForegroundHwnd && Win32Methods.GetWindowRect(fg, out var currentRect))
            {
                if (currentRect.Left != _downForegroundRect.Left
                    || currentRect.Top != _downForegroundRect.Top
                    || currentRect.Right != _downForegroundRect.Right
                    || currentRect.Bottom != _downForegroundRect.Bottom)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsOleOrShellDragActive()
    {
        // File Explorer, Desktop, and standard Windows shell drag sources display a visible SysDragImage window.
        var dragImageHwnd = Win32Methods.FindWindow("SysDragImage", null);
        if (dragImageHwnd != IntPtr.Zero && Win32Methods.IsWindowVisible(dragImageHwnd))
        {
            return true;
        }

        // Also check whether the foreground thread's mouse capture is held by an OLE drag helper window.
        var fg = Win32Methods.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            uint tid = Win32Methods.GetWindowThreadProcessId(fg, out _);
            var gui = new Win32Methods.GUITHREADINFO
            {
                cbSize = (uint)Marshal.SizeOf<Win32Methods.GUITHREADINFO>()
            };

            if (Win32Methods.GetGUIThreadInfo(tid, ref gui) && gui.hwndCapture != IntPtr.Zero)
            {
                var sb = new StringBuilder(64);
                if (Win32Methods.GetClassName(gui.hwndCapture, sb, sb.Capacity) > 0)
                {
                    var className = sb.ToString();
                    if (className.Equals("CLIPBRDWNDCLASS", StringComparison.OrdinalIgnoreCase)
                        || className.Equals("OleMainThreadWndClass", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private void ResetDragState()
    {
        _isLeftButtonDown = false;
        _startedInsideSelf = false;
        _isWindowMoveOrResize = false;
        _summonedDuringCurrentDrag = false;
        _downForegroundHwnd = IntPtr.Zero;
        _shakeDetector.Reset();
    }

    public void Dispose() => Stop();
}
