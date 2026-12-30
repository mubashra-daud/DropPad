using System.IO;
using System.Windows;
using System.Windows.Interop;
using DropShelf.Platform.Windows.Native;
using Microsoft.Win32;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using IDataObject = System.Windows.IDataObject;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Event-driven Win32 clipboard listener (AddClipboardFormatListener — zero polling).
/// Honors Windows sensitive/password-manager clipboard markers and clears history on lock or sleep.
/// </summary>
public sealed class ClipboardMonitor : IDisposable
{
    private const string FormatExcludeMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    private const string FormatCanIncludeHistory = "CanIncludeInClipboardHistory";
    private const string FormatViewerIgnore = "Clipboard Viewer Ignore";

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _listening;
    private bool _suppressNextCapture;

    public bool Enabled { get; set; }

    public event EventHandler<string>? PlainTextCaptured;
    public event EventHandler? SensitiveClearRequested;

    public bool Attach(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        Detach();
        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
        _listening = Win32Methods.AddClipboardFormatListener(hwnd);

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        return _listening;
    }

    public void Detach()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        if (_listening && _hwnd != IntPtr.Zero)
        {
            Win32Methods.RemoveClipboardFormatListener(_hwnd);
            _listening = false;
        }

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _hwnd = IntPtr.Zero;
    }

    public bool CopyExactText(string exactText)
    {
        try
        {
            _suppressNextCapture = true;
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, exactText);
            data.SetData(DataFormats.Text, exactText);
            // Mark copied-back items as local-only so Windows Cloud Clipboard doesn't sync them unexpectedly.
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch
        {
            _suppressNextCapture = false;
            return false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Methods.WM_CLIPBOARDUPDATE)
        {
            if (_suppressNextCapture)
            {
                _suppressNextCapture = false;
                return IntPtr.Zero;
            }

            if (Enabled)
            {
                TryInspectClipboard();
            }
        }

        return IntPtr.Zero;
    }

    private void TryInspectClipboard()
    {
        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data is null || HasSensitiveMarker(data))
            {
                return;
            }

            // Ignore file drops (only capture plain text clipboard history).
            if (data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }

            if (data.GetDataPresent(DataFormats.UnicodeText))
            {
                if (data.GetData(DataFormats.UnicodeText) is string text && text.Length > 0)
                {
                    PlainTextCaptured?.Invoke(this, text);
                }
            }
        }
        catch
        {
            // Clipboard may momentarily be locked by another application.
        }
    }

    private static bool HasSensitiveMarker(IDataObject data)
    {
        if (data.GetDataPresent(FormatExcludeMonitor) || data.GetDataPresent(FormatViewerIgnore))
        {
            return true;
        }

        if (data.GetDataPresent(FormatCanIncludeHistory))
        {
            try
            {
                var raw = data.GetData(FormatCanIncludeHistory);
                if (raw is MemoryStream ms && ms.Length >= 4)
                {
                    var buf = new byte[4];
                    ms.Position = 0;
                    _ = ms.Read(buf, 0, 4);
                    if (BitConverter.ToInt32(buf, 0) == 0)
                    {
                        return true;
                    }
                }
                else if (raw is int i && i == 0)
                {
                    return true;
                }
            }
            catch
            {
                return true;
            }
        }

        return false;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff)
        {
            SensitiveClearRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            SensitiveClearRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose() => Detach();
}
