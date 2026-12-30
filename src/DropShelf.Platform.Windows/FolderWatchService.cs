using System.Collections.Concurrent;
using System.IO;

namespace DropShelf.Platform.Windows;

public sealed record CaughtFileEventArgs(string FullPath, string SourceLabel);

/// <summary>
/// Optionally watches Windows Screenshots and/or Downloads folders and surfaces newly completed files onto DropShelf.
/// Filters out partial browser downloads (.crdownload, .part, .tmp) and waits until files are unlocked and non-empty.
/// </summary>
public sealed class FolderWatchService : IDisposable
{
    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".crdownload", ".part", ".partial", ".download", ".opdownload", ".ini", ".db", ".lnk"
    };

    private static readonly HashSet<string> ScreenshotExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".avif", ".heic"
    };

    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _recentEvents = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private bool _disposed;

    public event EventHandler<CaughtFileEventArgs>? FileCaught;

    public void Configure(bool watchScreenshots, bool watchDownloads)
    {
        lock (_gate)
        {
            StopAllWatchersLocked();
            if (_disposed)
            {
                return;
            }

            var watchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (watchScreenshots)
            {
                foreach (var dir in GetScreenshotDirectories())
                {
                    if (Directory.Exists(dir) && watchedDirs.Add(Path.GetFullPath(dir)))
                    {
                        StartWatcherLocked(dir, "Screenshot", imagesOnly: true);
                    }
                }
            }

            if (watchDownloads)
            {
                var downloads = ShellFileOperations.GetDownloadsDirectory();
                if (Directory.Exists(downloads) && watchedDirs.Add(Path.GetFullPath(downloads)))
                {
                    StartWatcherLocked(downloads, "Download", imagesOnly: false);
                }
            }
        }
    }

    public static IReadOnlyList<string> GetScreenshotDirectories()
    {
        var dirs = new List<string>();
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrWhiteSpace(pictures))
        {
            dirs.Add(Path.Combine(pictures, "Screenshots"));
        }

        string? oneDrive = Environment.GetEnvironmentVariable("OneDrive")
            ?? Environment.GetEnvironmentVariable("OneDriveConsumer");
        if (!string.IsNullOrWhiteSpace(oneDrive))
        {
            dirs.Add(Path.Combine(oneDrive, "Pictures", "Screenshots"));
        }

        return dirs
            .Select(d => Path.GetFullPath(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void StartWatcherLocked(string directory, string sourceLabel, bool imagesOnly)
    {
        try
        {
            var watcher = new FileSystemWatcher(directory)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            watcher.Created += (_, e) => OnCandidateFile(e.FullPath, sourceLabel, imagesOnly);
            watcher.Renamed += (_, e) => OnCandidateFile(e.FullPath, sourceLabel, imagesOnly);
            _watchers.Add(watcher);
        }
        catch
        {
            // Ignore unreadable or restricted folders.
        }
    }

    private void OnCandidateFile(string fullPath, string sourceLabel, bool imagesOnly)
    {
        if (_disposed || string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        string fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.StartsWith('.')
            || fileName.StartsWith("~$", StringComparison.Ordinal)
            || fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string ext = Path.GetExtension(fileName);
        if (IgnoredExtensions.Contains(ext))
        {
            return;
        }

        if (imagesOnly && !ScreenshotExtensions.Contains(ext))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (_recentEvents.TryGetValue(fullPath, out var lastSeen) && (now - lastSeen) < TimeSpan.FromSeconds(3))
        {
            return;
        }

        _recentEvents[fullPath] = now;
        PruneRecentCache(now);

        _ = Task.Run(async () =>
        {
            if (await WaitUntilFileReadyAsync(fullPath))
            {
                if (!_disposed)
                {
                    FileCaught?.Invoke(this, new CaughtFileEventArgs(fullPath, sourceLabel));
                }
            }
        });
    }

    private static async Task<bool> WaitUntilFileReadyAsync(string path)
    {
        // Wait up to ~6 seconds for the OS / browser to finish writing and release exclusive locks.
        for (int attempt = 0; attempt < 24; attempt++)
        {
            await Task.Delay(attempt == 0 ? 180 : 250).ConfigureAwait(false);
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                var attrs = File.GetAttributes(path);
                if (attrs.HasFlag(FileAttributes.Directory)
                    || attrs.HasFlag(FileAttributes.Hidden)
                    || attrs.HasFlag(FileAttributes.System)
                    || attrs.HasFlag(FileAttributes.Temporary))
                {
                    return false;
                }

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length > 0)
                {
                    return true;
                }
            }
            catch (IOException)
            {
                // Still being written — keep waiting.
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private void PruneRecentCache(DateTimeOffset now)
    {
        if (_recentEvents.Count < 64)
        {
            return;
        }

        foreach (var kv in _recentEvents)
        {
            if (now - kv.Value > TimeSpan.FromSeconds(15))
            {
                _recentEvents.TryRemove(kv.Key, out _);
            }
        }
    }

    private void StopAllWatchersLocked()
    {
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch
            {
            }
        }

        _watchers.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopAllWatchersLocked();
        }
    }
}
