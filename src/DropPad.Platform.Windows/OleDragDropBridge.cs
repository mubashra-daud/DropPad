using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using DropPad.Core.Models;
using DropPad.Core.Services;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using IDataObject = System.Windows.IDataObject;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace DropPad.Platform.Windows;

public static class OleDragDropBridge
{
    private const string PreferredDropEffectFormat = "Preferred DropEffect";
    private const string FileGroupDescriptorW = "FileGroupDescriptorW";
    private const string FileContentsFormat = "FileContents";
    private const string PngFormat = "PNG";
    private const long MaxVirtualFileBytes = 250L * 1024 * 1024; // 250 MB guardrail

    public static IReadOnlyList<string> ExtractDroppedPaths(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop)
            && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            return files.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        }

        return Array.Empty<string>();
    }

    /// <summary>
    /// Extracts virtual files dragged from Outlook, Mail, archive tools, or browsers
    /// (CFSTR_FILEDESCRIPTORW + CFSTR_FILECONTENTS) as well as raw dropped PNG/Bitmap images
    /// into DropPad's staging folder so every format becomes a real draggable file on the shelf.
    /// </summary>
    public static IReadOnlyList<string> ExtractVirtualOrImageDropsToStaging(IDataObject data, StagingManager staging)
    {
        var staged = new List<string>();

        if (data.GetDataPresent(FileGroupDescriptorW) && data.GetDataPresent(FileContentsFormat))
        {
            staged.AddRange(ExtractVirtualFiles(data, staging));
            if (staged.Count > 0)
            {
                return staged;
            }
        }

        if (data.GetDataPresent(PngFormat))
        {
            try
            {
                if (data.GetData(PngFormat) is MemoryStream pngStream && pngStream.Length > 0 && pngStream.Length <= MaxVirtualFileBytes)
                {
                    string jobDir = staging.CreateJobDirectory("drop");
                    string outPath = Path.Combine(jobDir, $"Dropped-Image-{DateTime.Now:HHmmss}.png");
                    pngStream.Position = 0;
                    using var fs = File.Create(outPath);
                    pngStream.CopyTo(fs);
                    staged.Add(outPath);
                    return staged;
                }
            }
            catch
            {
                // Fall through to Bitmap check.
            }
        }

        if (data.GetDataPresent(DataFormats.Bitmap))
        {
            try
            {
                if (data.GetData(DataFormats.Bitmap) is BitmapSource bmp)
                {
                    string jobDir = staging.CreateJobDirectory("drop");
                    string outPath = Path.Combine(jobDir, $"Dropped-Image-{DateTime.Now:HHmmss}.png");
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var fs = File.Create(outPath);
                    encoder.Save(fs);
                    staged.Add(outPath);
                    return staged;
                }
            }
            catch
            {
                // Ignore unsupported bitmap payloads.
            }
        }

        return staged;
    }

    public static string? ExtractDroppedText(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop))
        {
            return null;
        }

        if (data.GetDataPresent(DataFormats.UnicodeText)
            && data.GetData(DataFormats.UnicodeText) is string text
            && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        if (data.GetDataPresent(DataFormats.Text)
            && data.GetData(DataFormats.Text) is string ansiText
            && !string.IsNullOrWhiteSpace(ansiText))
        {
            return ansiText;
        }

        return null;
    }

    public static bool CanAcceptDrop(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop)
        || (data.GetDataPresent(FileGroupDescriptorW) && data.GetDataPresent(FileContentsFormat))
        || data.GetDataPresent(PngFormat)
        || data.GetDataPresent(DataFormats.Bitmap)
        || data.GetDataPresent(DataFormats.UnicodeText)
        || data.GetDataPresent(DataFormats.Text);

    public static bool CanAcceptFileDropOnly(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop);

    /// <summary>
    /// Initiates a native Windows OLE drag-and-drop session carrying one or more file paths.
    /// Explicitly sets CFSTR_PREFERREDDROPEFFECT so File Explorer honors Copy vs. Cut mode
    /// reliably even when dragging between folders on the same NTFS volume.
    /// </summary>
    public static DragDropEffects StartFileDrag(
        DependencyObject dragSource,
        IReadOnlyList<string> filePaths,
        TransferMode mode)
    {
        var existing = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (existing.Length == 0)
        {
            return DragDropEffects.None;
        }

        var dataObject = new DataObject();
        dataObject.SetData(DataFormats.FileDrop, existing);

        int preferredEffect = mode == TransferMode.Cut
            ? (int)DragDropEffects.Move
            : (int)DragDropEffects.Copy;

        var effectStream = new MemoryStream(BitConverter.GetBytes(preferredEffect));
        dataObject.SetData(PreferredDropEffectFormat, effectStream);

        var allowedEffects = mode == TransferMode.Cut
            ? DragDropEffects.Move | DragDropEffects.Copy
            : DragDropEffects.Copy;

        return DragDrop.DoDragDrop(dragSource, dataObject, allowedEffects);
    }

    public static DragDropEffects StartTextDrag(DependencyObject dragSource, string exactText)
    {
        if (string.IsNullOrEmpty(exactText))
        {
            return DragDropEffects.None;
        }

        var dataObject = new DataObject();
        dataObject.SetData(DataFormats.UnicodeText, exactText);
        dataObject.SetData(DataFormats.Text, exactText);
        return DragDrop.DoDragDrop(dragSource, dataObject, DragDropEffects.Copy);
    }

    private static List<string> ExtractVirtualFiles(IDataObject data, StagingManager staging)
    {
        var results = new List<string>();
        try
        {
            if (data.GetData(FileGroupDescriptorW) is not MemoryStream descStream)
            {
                return results;
            }

            byte[] descBytes = descStream.ToArray();
            if (descBytes.Length < 4)
            {
                return results;
            }

            int count = BitConverter.ToInt32(descBytes, 0);
            if (count <= 0 || count > 64)
            {
                return results;
            }

            const int descriptorSize = 592; // sizeof(FILEDESCRIPTORW)
            const int fileNameOffset = 72;  // offset of cFileName[260] in FILEDESCRIPTORW
            const int fileNameBytes = 520;  // 260 UTF-16 chars

            var comData = data as ComIDataObject;
            short contentsFormatId = (short)DataFormats.GetDataFormat(FileContentsFormat).Id;

            for (int i = 0; i < count; i++)
            {
                int entryOffset = 4 + (i * descriptorSize);
                if (entryOffset + descriptorSize > descBytes.Length)
                {
                    break;
                }

                string rawName = Encoding.Unicode.GetString(descBytes, entryOffset + fileNameOffset, fileNameBytes);
                int nullIdx = rawName.IndexOf('\0');
                if (nullIdx >= 0)
                {
                    rawName = rawName[..nullIdx];
                }

                string safeName = SanitizeFileName(Path.GetFileName(rawName));
                if (string.IsNullOrWhiteSpace(safeName))
                {
                    safeName = $"Dropped-File-{i + 1}.bin";
                }

                byte[]? payload = TryReadVirtualFileContents(comData, data, contentsFormatId, i);
                if (payload is null || payload.Length == 0 || payload.Length > MaxVirtualFileBytes)
                {
                    continue;
                }

                string jobDir = staging.CreateJobDirectory("drop");
                string outPath = Path.Combine(jobDir, safeName);
                File.WriteAllBytes(outPath, payload);
                results.Add(outPath);
            }
        }
        catch
        {
            // Ignore malformed virtual file descriptors.
        }

        return results;
    }

    private static byte[]? TryReadVirtualFileContents(ComIDataObject? comData, IDataObject managedData, short formatId, int index)
    {
        if (comData is not null)
        {
            var fmt = new FORMATETC
            {
                cfFormat = formatId,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = index,
                ptd = IntPtr.Zero,
                tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL
            };

            try
            {
                comData.GetData(ref fmt, out var medium);
                try
                {
                    if (medium.tymed == TYMED.TYMED_ISTREAM && medium.unionmember != IntPtr.Zero)
                    {
                        var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                        try
                        {
                            return ReadComStream(stream);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(stream);
                        }
                    }

                    if (medium.tymed == TYMED.TYMED_HGLOBAL && medium.unionmember != IntPtr.Zero)
                    {
                        IntPtr ptr = GlobalLock(medium.unionmember);
                        if (ptr != IntPtr.Zero)
                        {
                            try
                            {
                                long size = (long)GlobalSize(medium.unionmember).ToUInt64();
                                if (size > 0 && size <= MaxVirtualFileBytes)
                                {
                                    byte[] buf = new byte[size];
                                    Marshal.Copy(ptr, buf, 0, (int)size);
                                    return buf;
                                }
                            }
                            finally
                            {
                                GlobalUnlock(medium.unionmember);
                            }
                        }
                    }
                }
                finally
                {
                    ReleaseStgMedium(ref medium);
                }
            }
            catch
            {
                // Fall back to managed stream lookup for single-file drags.
            }
        }

        if (index == 0 && managedData.GetData(FileContentsFormat) is MemoryStream ms)
        {
            return ms.ToArray();
        }

        return null;
    }

    private static byte[] ReadComStream(IStream stream)
    {
        using var ms = new MemoryStream();
        byte[] chunk = new byte[65536];
        IntPtr readPtr = Marshal.AllocCoTaskMem(sizeof(int));
        try
        {
            while (true)
            {
                stream.Read(chunk, chunk.Length, readPtr);
                int bytesRead = Marshal.ReadInt32(readPtr);
                if (bytesRead <= 0)
                {
                    break;
                }

                if (ms.Length + bytesRead > MaxVirtualFileBytes)
                {
                    return Array.Empty<byte>();
                }

                ms.Write(chunk, 0, bytesRead);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(readPtr);
        }

        return ms.ToArray();
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        string clean = sb.ToString().Trim().Trim('.');
        return clean is "." or ".." ? string.Empty : clean;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr GlobalSize(IntPtr hMem);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);
}
