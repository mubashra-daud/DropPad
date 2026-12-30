namespace DropShelf.Core.Services;

/// <summary>
/// Manages private per-job staging folders for DropShelf-generated artifacts.
/// Strictly guarantees that cleanup never touches external user files outside the staging root.
/// </summary>
public sealed class StagingManager
{
    public string StagingRoot { get; }

    public StagingManager(string? stagingRoot = null)
    {
        var baseDir = stagingRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DropPad",
            "Staging");

        StagingRoot = NormalizeDirectoryPath(baseDir);
        Directory.CreateDirectory(StagingRoot);
    }

    public string CreateJobDirectory(string prefix = "job")
    {
        var safePrefix = new string(prefix.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(safePrefix))
        {
            safePrefix = "job";
        }

        var jobDir = Path.Combine(StagingRoot, $"{safePrefix}-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(jobDir);
        return jobDir;
    }

    public bool IsInsideStaging(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var resolved = Path.GetFullPath(path);
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            // Ensure the path is strictly inside StagingRoot (with trailing separator boundary).
            return resolved.StartsWith(StagingRoot, comparison)
                && resolved.Length > StagingRoot.Length;
        }
        catch
        {
            return false;
        }
    }

    public int CleanupUnreferenced(IEnumerable<string> activeStagedPaths)
    {
        if (!Directory.Exists(StagingRoot))
        {
            return 0;
        }

        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var referenced = new HashSet<string>(comparer);
        foreach (var path in activeStagedPaths)
        {
            if (IsInsideStaging(path))
            {
                referenced.Add(Path.GetFullPath(path));
            }
        }

        int removedCount = 0;

        foreach (var file in Directory.EnumerateFiles(StagingRoot, "*", SearchOption.AllDirectories))
        {
            var fullPath = Path.GetFullPath(file);
            if (!IsInsideStaging(fullPath))
            {
                continue;
            }

            if (referenced.Contains(fullPath) || IsUnderReferencedDirectory(fullPath, referenced, comparer))
            {
                continue;
            }

            if (TryDeleteFile(fullPath))
            {
                removedCount++;
            }
        }

        // Remove empty job subdirectories bottom-up.
        var directories = Directory.EnumerateDirectories(StagingRoot, "*", SearchOption.AllDirectories)
            .OrderByDescending(d => d.Length)
            .ToList();

        foreach (var dir in directories)
        {
            var fullDir = Path.GetFullPath(dir);
            if (!IsInsideStaging(fullDir) || referenced.Contains(fullDir))
            {
                continue;
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(fullDir).Any())
                {
                    Directory.Delete(fullDir, recursive: false);
                }
            }
            catch
            {
                // Ignore locked or already-removed directories.
            }
        }

        return removedCount;
    }

    public void PurgeAll()
    {
        CleanupUnreferenced(Array.Empty<string>());
    }

    private static bool IsUnderReferencedDirectory(string candidatePath, HashSet<string> referenced, StringComparer comparer)
    {
        var comparison = comparer == StringComparer.OrdinalIgnoreCase
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        foreach (var refPath in referenced)
        {
            var dirPrefix = refPath.EndsWith(Path.DirectorySeparatorChar)
                ? refPath
                : refPath + Path.DirectorySeparatorChar;
            if (candidatePath.StartsWith(dirPrefix, comparison))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                return true;
            }
        }
        catch
        {
            // File may be temporarily locked by another process.
        }

        return false;
    }

    private static string NormalizeDirectoryPath(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full + Path.DirectorySeparatorChar;
    }
}
