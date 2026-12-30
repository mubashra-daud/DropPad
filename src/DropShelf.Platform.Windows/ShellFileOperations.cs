using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using DropShelf.Core.Services;
using DropShelf.Platform.Windows.Native;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Native Windows shell file operations: Recycle Bin with Undo support, Known Folder resolution,
/// and Clipboard path copying.
/// </summary>
public static class ShellFileOperations
{
    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string GetDesktopDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static string GetDownloadsDirectory()
    {
        IntPtr pPath = IntPtr.Zero;
        try
        {
            if (Win32Methods.SHGetKnownFolderPath(FolderIdDownloads, 0, IntPtr.Zero, out pPath) == 0
                && pPath != IntPtr.Zero)
            {
                var path = Marshal.PtrToStringUni(pPath);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return path;
                }
            }
        }
        catch
        {
        }
        finally
        {
            if (pPath != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pPath);
            }
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
    }

    public static OperationOutcome CopyPathsToClipboard(IReadOnlyList<string> paths)
    {
        var valid = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (valid.Count == 0)
        {
            return new OperationOutcome(false, false, "No file paths to copy.");
        }

        string text = string.Join(Environment.NewLine, valid);
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        data.SetData(DataFormats.Text, text);

        try
        {
            Clipboard.SetDataObject(data, copy: true);
            return new OperationOutcome(
                Succeeded: true,
                WasCanceled: false,
                Summary: valid.Count == 1
                    ? $"Copied path: {Path.GetFileName(valid[0])}"
                    : $"Copied {valid.Count} file paths");
        }
        catch (Exception ex)
        {
            return new OperationOutcome(false, false, $"Clipboard busy: {ex.Message}");
        }
    }

    public static async Task<OperationOutcome> SendToRecycleBinAsync(
        IReadOnlyList<string> paths,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var existing = paths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existing.Count == 0)
        {
            return new OperationOutcome(false, false, "No valid files to move to Recycle Bin.");
        }

        var trashed = new List<string>();
        int failedCount = 0;

        try
        {
            await Task.Run(() =>
            {
                for (int i = 0; i < existing.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string path = existing[i].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    progress?.Report(new OperationProgress(
                        "Moving to Recycle Bin",
                        $"{Path.GetFileName(path)} ({i + 1}/{existing.Count})",
                        (double)i / existing.Count));

                    var op = new Win32Methods.SHFILEOPSTRUCT
                    {
                        wFunc = Win32Methods.FO_DELETE,
                        pFrom = path + "\0\0",
                        fFlags = Win32Methods.FOF_ALLOWUNDO
                                 | Win32Methods.FOF_NOCONFIRMATION
                                 | Win32Methods.FOF_SILENT
                                 | Win32Methods.FOF_NOERRORUI
                    };

                    int result = Win32Methods.SHFileOperation(ref op);
                    if (result == 0 && !op.fAnyOperationsAborted)
                    {
                        trashed.Add(existing[i]);
                    }
                    else
                    {
                        failedCount++;
                    }
                }
            }, cancellationToken).ConfigureAwait(false);

            progress?.Report(new OperationProgress("Moving to Recycle Bin", "Done", 1.0));

            if (trashed.Count == 0)
            {
                return new OperationOutcome(false, false, "Could not move selected items to Recycle Bin.");
            }

            string summary = failedCount > 0
                ? $"Sent {trashed.Count} to Recycle Bin ({failedCount} failed)"
                : $"Sent {trashed.Count} item{(trashed.Count == 1 ? "" : "s")} to Recycle Bin";

            return new OperationOutcome(
                Succeeded: failedCount == 0,
                WasCanceled: false,
                Summary: summary,
                CompletedRemovedPaths: trashed);
        }
        catch (OperationCanceledException)
        {
            string summary = trashed.Count > 0
                ? $"Canceled after sending {trashed.Count} item{(trashed.Count == 1 ? "" : "s")} to Recycle Bin"
                : "Recycle Bin action canceled";

            return new OperationOutcome(false, true, summary, CompletedRemovedPaths: trashed);
        }
    }
}
