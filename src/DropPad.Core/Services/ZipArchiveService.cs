using System.IO.Compression;

namespace DropPad.Core.Services;

/// <summary>
/// Creates maximum-compression ZIP archives inside private DropPad staging directories.
/// Preserves duplicate filenames from different source directories under Source-N folders
/// and deletes partial archives on cancellation or error.
/// </summary>
public sealed class ZipArchiveService
{
    private readonly StagingManager _staging;

    public ZipArchiveService(StagingManager staging)
    {
        _staging = staging;
    }

    public async Task<OperationOutcome> CreateArchiveAsync(
        IReadOnlyList<string> inputPaths,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var existing = inputPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existing.Count == 0)
        {
            return new OperationOutcome(false, false, "No valid files to compress.");
        }

        string jobDir = _staging.CreateJobDirectory("zip");
        string archiveName = DetermineArchiveName(existing);
        string archivePath = Path.Combine(jobDir, archiveName);

        try
        {
            var entries = BuildArchiveEntries(existing, cancellationToken);
            if (entries.Count == 0)
            {
                TryDeleteDirectory(jobDir);
                return new OperationOutcome(false, false, "Selected folders contain no files to archive.");
            }

            await Task.Run(() =>
            {
                using var stream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false);

                for (int i = 0; i < entries.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var (sourcePath, entryName, isEmptyDir) = entries[i];
                    progress?.Report(new OperationProgress(
                        "Creating ZIP",
                        $"{Path.GetFileName(sourcePath)} ({i + 1}/{entries.Count})",
                        (double)i / entries.Count));

                    if (isEmptyDir)
                    {
                        zip.CreateEntry(entryName.EndsWith('/') ? entryName : entryName + "/");
                    }
                    else
                    {
                        zip.CreateEntryFromFile(sourcePath, entryName, CompressionLevel.SmallestSize);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            long finalSize = new FileInfo(archivePath).Length;
            progress?.Report(new OperationProgress("Creating ZIP", "Done", 1.0));

            return new OperationOutcome(
                Succeeded: true,
                WasCanceled: false,
                Summary: $"Created {archiveName} ({ByteSizeFormatter.Format(finalSize)})",
                GeneratedStagedPaths: [archivePath]);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(jobDir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(jobDir);
            return new OperationOutcome(false, false, $"ZIP creation failed: {ex.Message}");
        }
    }

    private static List<(string SourcePath, string EntryName, bool IsEmptyDir)> BuildArchiveEntries(
        IReadOnlyList<string> inputs,
        CancellationToken ct)
    {
        // Group inputs by their parent directory so inputs from different directories
        // with identical names are isolated into Source-1, Source-2, etc.
        var parentDirs = inputs
            .Select(p => Path.GetDirectoryName(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? string.Empty)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool useSourcePrefixes = parentDirs.Count > 1;
        var parentPrefixMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (useSourcePrefixes)
        {
            for (int i = 0; i < parentDirs.Count; i++)
            {
                parentPrefixMap[parentDirs[i]] = $"Source-{i + 1}";
            }
        }

        var entries = new List<(string SourcePath, string EntryName, bool IsEmptyDir)>();

        foreach (var path in inputs)
        {
            ct.ThrowIfCancellationRequested();

            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Path.GetDirectoryName(trimmed) ?? string.Empty;
            var name = Path.GetFileName(trimmed);
            var prefix = useSourcePrefixes ? parentPrefixMap[parent] + "/" : string.Empty;

            if (File.Exists(trimmed))
            {
                entries.Add((trimmed, prefix + name, false));
            }
            else if (Directory.Exists(trimmed))
            {
                var enumOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                var files = Directory.EnumerateFiles(trimmed, "*", enumOptions).ToList();
                if (files.Count == 0)
                {
                    entries.Add((trimmed, prefix + name + "/", true));
                }
                else
                {
                    foreach (var file in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        var rel = Path.GetRelativePath(trimmed, file).Replace('\\', '/');
                        entries.Add((file, $"{prefix}{name}/{rel}", false));
                    }
                }
            }
        }

        return entries;
    }

    private static string DetermineArchiveName(IReadOnlyList<string> inputs)
    {
        if (inputs.Count == 1)
        {
            var trimmed = inputs[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var baseName = Directory.Exists(trimmed)
                ? Path.GetFileName(trimmed)
                : Path.GetFileNameWithoutExtension(trimmed);

            if (!string.IsNullOrWhiteSpace(baseName))
            {
                return $"{baseName}.zip";
            }
        }

        return $"DropPad-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }
}
