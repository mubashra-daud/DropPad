using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using DropShelf.Core.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinRT;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Invokes the native Windows 11 Share Sheet (Nearby Sharing, Phone Link, Mail, Teams, etc.)
/// via a temporary active top-level host window (Windows refuses ShowShareUIForWindow on WS_EX_NOACTIVATE/TOOLWINDOW HWNDs).
/// </summary>
public static class WindowsShareService
{
    private static readonly Guid DataTransferManagerIid = new("a5caee9b-8708-49d1-8d36-67d25a8da00c");

    // Keep strong references alive while the Share UI is active so COM callbacks are never GC'd.
    private static DataTransferManager? _activeDtm;
    private static Window? _activeShareHost;

    [ComImport]
    [Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow([In] IntPtr appWindow, [In] ref Guid riid);
        void ShowShareUIForWindow(IntPtr appWindow);
    }

    public static async Task<OperationOutcome> ShareAsync(
        Window ownerWindow,
        IReadOnlyList<string> filePaths,
        string? textOrUrl = null)
    {
        var filesOnly = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (filesOnly.Count == 0 && string.IsNullOrWhiteSpace(textOrUrl))
        {
            return new OperationOutcome(false, false, "Select files or text to share (folders can be Zipped first).");
        }

        try
        {
            var storageItems = new List<IStorageItem>();
            foreach (var path in filesOnly)
            {
                storageItems.Add(await StorageFile.GetFileFromPathAsync(path));
            }

            // Close any previous hidden share host cleanly.
            CloseActiveHost();

            // Create a normal, activatable 1x1 host window anchored at the shelf center so Windows accepts ShowShareUIForWindow.
            var host = new Window
            {
                Title = "DropPad Share",
                Width = 1,
                Height = 1,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                Left = ownerWindow.Left + (ownerWindow.ActualWidth / 2.0),
                Top = ownerWindow.Top + (ownerWindow.ActualHeight / 2.0)
            };

            _activeShareHost = host;
            host.Show();
            host.Activate();

            var hwnd = new WindowInteropHelper(host).Handle;
            if (hwnd == IntPtr.Zero)
            {
                CloseActiveHost();
                return new OperationOutcome(false, false, "Could not initialize Windows Share host.");
            }

            var interop = DataTransferManager.As<IDataTransferManagerInterop>();
            Guid iid = DataTransferManagerIid;
            IntPtr dtmPtr = interop.GetForWindow(hwnd, ref iid);
            var dtm = MarshalInterface<DataTransferManager>.FromAbi(dtmPtr);
            _activeDtm = dtm;

            void Handler(DataTransferManager sender, DataRequestedEventArgs args)
            {
                sender.DataRequested -= Handler;
                var deferral = args.Request.GetDeferral();
                try
                {
                    var request = args.Request;
                    request.Data.Properties.Title = storageItems.Count > 0
                        ? (storageItems.Count == 1 ? Path.GetFileName(filesOnly[0]) : $"{storageItems.Count} files from DropPad")
                        : "Shared from DropPad";
                    request.Data.Properties.Description = "Shared via DropPad";

                    if (storageItems.Count > 0)
                    {
                        request.Data.SetStorageItems(storageItems);
                    }

                    if (!string.IsNullOrWhiteSpace(textOrUrl))
                    {
                        if (Uri.TryCreate(textOrUrl.Trim(), UriKind.Absolute, out var uri)
                            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        {
                            request.Data.SetWebLink(uri);
                        }
                        else
                        {
                            request.Data.SetText(textOrUrl);
                        }
                    }
                }
                finally
                {
                    deferral.Complete();
                }
            }

            dtm.DataRequested += Handler;
            interop.ShowShareUIForWindow(hwnd);

            // Clean up the 1x1 invisible host once user finishes interacting with the Share sheet.
            host.Deactivated += (_, _) =>
            {
                _ = host.Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(1500);
                    if (ReferenceEquals(_activeShareHost, host))
                    {
                        CloseActiveHost();
                    }
                });
            };

            return new OperationOutcome(true, false, "Opened Windows Share");
        }
        catch (Exception ex)
        {
            CloseActiveHost();
            return new OperationOutcome(false, false, $"Windows Share unavailable: {ex.Message}");
        }
    }

    private static void CloseActiveHost()
    {
        _activeDtm = null;
        if (_activeShareHost is not null)
        {
            try
            {
                _activeShareHost.Close();
            }
            catch
            {
            }

            _activeShareHost = null;
        }
    }
}
