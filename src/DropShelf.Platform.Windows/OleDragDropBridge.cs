using System.IO;
using System.Windows;
using DropShelf.Core.Models;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using IDataObject = System.Windows.IDataObject;

namespace DropShelf.Platform.Windows;

public static class OleDragDropBridge
{
    private const string PreferredDropEffectFormat = "Preferred DropEffect";

    public static IReadOnlyList<string> ExtractDroppedPaths(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop)
            && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            return files.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        }

        return Array.Empty<string>();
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
}
