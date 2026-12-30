using DropPad.Core.Models;

namespace DropPad.Core.Services;

/// <summary>
/// Routes files and directories to a destination folder (e.g. Desktop or Downloads)
/// with automatic collision numbering, Copy/Cut semantics, progress, and cancellation.
/// </summary>
public sealed class FileRoutingService
{
    public static string ResolveUniqueTargetPath(string destinationDirectory, string itemName, bool isDirectory)
    {
        string safeName = Path.GetFileName(itemName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..")
        {
            safeName = $"item-{Guid.NewGuid():N}";
        }

        string destFull = Path.GetFullPath(destinationDirectory);
        string initial = Path.GetFullPath(Path.Combine(destFull, safeName));
        if (!IsSubPathOf(initial, destFull))
        {
            throw new InvalidOperationException("Resolved target path escapes destination directory.");
        }

        if (!File.Exists(initial) && !Directory.Exists(initial))
        {
            return initial;
        }

        string stem = isDirectory ? safeName : Path.GetFileNameWithoutExtension(safeName);
        string ext = isDirectory ? string.Empty : Path.GetExtension(safeName);

        for (int n = 2; n < 10_000; n++)
        {
            string candidate = Path.Combine(destFull, $"{stem} ({n}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(destFull, $"{stem}-{Guid.NewGuid():N}{ext}");
    }

    public async Task<OperationOutcome> RouteToDirectoryAsync(
        IReadOnlyList<string> sourcePaths,
        string destinationDirectory,
        string destinationLabel,
        TransferMode mode,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var existing = sourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existing.Count == 0)
        {
            return new OperationOutcome(false, false, $"No valid files to send to {destinationLabel}.");
        }

        Directory.CreateDirectory(destinationDirectory);
        string destNormalized = Path.GetFullPath(destinationDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var movedCompleted = new List<string>();
        int transferred = 0;
        int skippedSameDir = 0;
        string verb = mode == TransferMode.Cut ? "Moving" : "Copying";
        string pastVerb = mode == TransferMode.Cut ? "Moved" : "Copied";

        try
        {
            await Task.Run(() =>
            {
                for (int i = 0; i < existing.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string src = existing[i].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    bool isDir = Directory.Exists(src);
                    string name = Path.GetFileName(src);
                    string srcParent = (Path.GetDirectoryName(src) ?? string.Empty)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                    progress?.Report(new OperationProgress(
                        $"{verb} to {destinationLabel}",
                        $"{name} ({i + 1}/{existing.Count})",
                        (double)i / existing.Count));

                    // In Cut mode, moving an item into its own parent folder is a safe no-op.
                    if (mode == TransferMode.Cut && srcParent.Equals(destNormalized, StringComparison.OrdinalIgnoreCase))
                    {
                        skippedSameDir++;
                        continue;
                    }

                    // Prevent copying/moving a folder into itself.
                    if (isDir && IsSubPathOf(destNormalized, src))
                    {
                        skippedSameDir++;
                        continue;
                    }

                    string target = ResolveUniqueTargetPath(destNormalized, name, isDir);

                    if (mode == TransferMode.Cut)
                    {
                        MoveEntry(src, target, isDir, cancellationToken);
                        movedCompleted.Add(src);
                    }
                    else
                    {
                        CopyEntry(src, target, isDir, cancellationToken);
                    }

                    transferred++;
                }
            }, cancellationToken).ConfigureAwait(false);

            progress?.Report(new OperationProgress($"{verb} to {destinationLabel}", "Done", 1.0));

            string summary = transferred == 0 && skippedSameDir > 0
                ? $"Already in {destinationLabel}"
                : $"{pastVerb} {transferred} item{(transferred == 1 ? "" : "s")} to {destinationLabel}";

            return new OperationOutcome(
                Succeeded: true,
                WasCanceled: false,
                Summary: summary,
                CompletedRemovedPaths: movedCompleted);
        }
        catch (OperationCanceledException)
        {
            string partial = transferred > 0
                ? $"Canceled after {pastVerb.ToLowerInvariant()} {transferred} item{(transferred == 1 ? "" : "s")} to {destinationLabel}"
                : $"{verb} to {destinationLabel} canceled";

            return new OperationOutcome(
                Succeeded: false,
                WasCanceled: true,
                Summary: partial,
                CompletedRemovedPaths: movedCompleted);
        }
        catch (Exception ex)
        {
            return new OperationOutcome(
                Succeeded: false,
                WasCanceled: false,
                Summary: $"{verb} to {destinationLabel} failed: {ex.Message}",
                CompletedRemovedPaths: movedCompleted);
        }
    }

    private static void MoveEntry(string src, string target, bool isDir, CancellationToken ct)
    {
        if (isDir)
        {
            try
            {
                Directory.Move(src, target);
            }
            catch (IOException)
            {
                // Cross-volume directory move: copy then delete source.
                CopyDirectoryRecursive(src, target, ct);
                Directory.Delete(src, recursive: true);
            }
        }
        else
        {
            try
            {
                File.Move(src, target);
            }
            catch (IOException)
            {
                CopyFileWithCancel(src, target, ct);
                File.Delete(src);
            }
        }
    }

    private static void CopyEntry(string src, string target, bool isDir, CancellationToken ct)
    {
        if (isDir)
        {
            CopyDirectoryRecursive(src, target, ct);
        }
        else
        {
            CopyFileWithCancel(src, target, ct);
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string destDir, CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        try
        {
            var topOnlyNoSymlinks = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var file in Directory.EnumerateFiles(srcDir, "*", topOnlyNoSymlinks))
            {
                ct.ThrowIfCancellationRequested();
                CopyFileWithCancel(file, Path.Combine(destDir, Path.GetFileName(file)), ct);
            }

            foreach (var subDir in Directory.EnumerateDirectories(srcDir, "*", topOnlyNoSymlinks))
            {
                ct.ThrowIfCancellationRequested();
                CopyDirectoryRecursive(subDir, Path.Combine(destDir, Path.GetFileName(subDir)), ct);
            }
        }
        catch
        {
            try
            {
                if (Directory.Exists(destDir))
                {
                    Directory.Delete(destDir, recursive: true);
                }
            }
            catch
            {
            }

            throw;
        }
    }

    private static void CopyFileWithCancel(string src, string dest, CancellationToken ct)
    {
        const int bufferSize = 256 * 1024;
        var buffer = new byte[bufferSize];

        try
        {
            using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize);
            using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize);

            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
            }
        }
        catch
        {
            try
            {
                if (File.Exists(dest))
                {
                    File.Delete(dest);
                }
            }
            catch
            {
            }

            throw;
        }
    }

    private static bool IsSubPathOf(string candidate, string parent)
    {
        var prefix = parent.EndsWith(Path.DirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return candidate.Equals(parent, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
