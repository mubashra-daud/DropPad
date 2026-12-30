using System.IO.Compression;
using DropPad.Core.Models;
using DropPad.Core.Services;
using Xunit;

namespace DropPad.Core.Tests;

public sealed class QuickActionsTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _stagingRoot;
    private readonly StagingManager _staging;

    public QuickActionsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dropshelf-p3-{Guid.NewGuid():N}");
        _stagingRoot = Path.Combine(_tempRoot, "Staging");
        Directory.CreateDirectory(_stagingRoot);
        _staging = new StagingManager(_stagingRoot);
    }

    [Fact]
    public async Task ZipArchiveService_IsolatesDuplicateFilenamesAcrossDirectories()
    {
        var dirA = Path.Combine(_tempRoot, "DirA");
        var dirB = Path.Combine(_tempRoot, "DirB");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var fileA = Path.Combine(dirA, "notes.txt");
        var fileB = Path.Combine(dirB, "notes.txt");
        File.WriteAllText(fileA, "from-A");
        File.WriteAllText(fileB, "from-B");

        var zipService = new ZipArchiveService(_staging);
        var outcome = await zipService.CreateArchiveAsync([fileA, fileB]);

        Assert.True(outcome.Succeeded);
        Assert.NotNull(outcome.GeneratedStagedPaths);
        var archivePath = Assert.Single(outcome.GeneratedStagedPaths);
        Assert.True(_staging.IsInsideStaging(archivePath));
        Assert.True(File.Exists(archivePath));

        using var zip = ZipFile.OpenRead(archivePath);
        Assert.Equal(2, zip.Entries.Count);
        var contents = zip.Entries
            .Select(e =>
            {
                using var reader = new StreamReader(e.Open());
                return (e.FullName, Content: reader.ReadToEnd());
            })
            .ToList();

        Assert.Contains(contents, c => c.FullName == "Source-1/notes.txt" && c.Content == "from-A");
        Assert.Contains(contents, c => c.FullName == "Source-2/notes.txt" && c.Content == "from-B");
    }

    [Fact]
    public async Task ZipArchiveService_CleansUpStagingWhenCanceled()
    {
        var src = Path.Combine(_tempRoot, "sample.txt");
        File.WriteAllText(src, "hello world");

        var zipService = new ZipArchiveService(_staging);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            zipService.CreateArchiveAsync([src], cancellationToken: cts.Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_stagingRoot));
    }

    [Fact]
    public async Task FileRoutingService_ResolvesCollisionsAndHonorsCopyVsCut()
    {
        var srcDir = Path.Combine(_tempRoot, "Src");
        var destDir = Path.Combine(_tempRoot, "Dest");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(destDir);

        var existingDest = Path.Combine(destDir, "report.txt");
        File.WriteAllText(existingDest, "existing");

        var srcFile = Path.Combine(srcDir, "report.txt");
        File.WriteAllText(srcFile, "new-copy");

        var router = new FileRoutingService();

        // Copy mode keeps source and creates "report (2).txt"
        var copyOutcome = await router.RouteToDirectoryAsync([srcFile], destDir, "Dest", TransferMode.Copy);
        Assert.True(copyOutcome.Succeeded);
        Assert.True(File.Exists(srcFile));
        Assert.True(File.Exists(Path.Combine(destDir, "report (2).txt")));
        Assert.Empty(copyOutcome.CompletedRemovedPaths ?? Array.Empty<string>());

        // Cut mode moves source to "report (3).txt" and reports removal
        var cutOutcome = await router.RouteToDirectoryAsync([srcFile], destDir, "Dest", TransferMode.Cut);
        Assert.True(cutOutcome.Succeeded);
        Assert.False(File.Exists(srcFile));
        Assert.True(File.Exists(Path.Combine(destDir, "report (3).txt")));
        Assert.Contains(srcFile, cutOutcome.CompletedRemovedPaths!);
    }

    [Fact]
    public async Task FileRoutingService_CutIntoSameDirectoryIsSafeNoOp()
    {
        var destDir = Path.Combine(_tempRoot, "Same");
        Directory.CreateDirectory(destDir);
        var file = Path.Combine(destDir, "stay.txt");
        File.WriteAllText(file, "keep");

        var router = new FileRoutingService();
        var outcome = await router.RouteToDirectoryAsync([file], destDir, "Same", TransferMode.Cut);

        Assert.True(outcome.Succeeded);
        Assert.True(File.Exists(file));
        Assert.Empty(outcome.CompletedRemovedPaths ?? Array.Empty<string>());
    }

    [Fact]
    public void ShelfStore_RemoveByPaths_ReconcilesItemsInsideStack()
    {
        var f1 = Path.Combine(_tempRoot, "a.txt");
        var f2 = Path.Combine(_tempRoot, "b.txt");
        File.WriteAllText(f1, "a");
        File.WriteAllText(f2, "b");

        var store = new ShelfStore(_staging);
        store.AddPaths([f1, f2]);
        Assert.True(store.StackAll());
        Assert.Single(store.Items);
        Assert.True(store.Items[0].IsStack);

        int removed = store.RemoveByPaths([f1], recordInHistory: false);
        Assert.Equal(1, removed);
        Assert.Single(store.Items);
        Assert.False(store.Items[0].IsStack);
        Assert.Equal(f2, store.Items[0].FilePath);
    }

    [Fact]
    public async Task OperationCoordinator_EnforcesSingleFlightExecution()
    {
        var coordinator = new OperationCoordinator();
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();

        var firstTask = coordinator.RunAsync("First", async (_, ct) =>
        {
            started.SetResult();
            await release.Task.WaitAsync(ct);
            return new OperationOutcome(true, false, "Done");
        });

        await started.Task;
        Assert.True(coordinator.IsRunning);

        var secondOutcome = await coordinator.RunAsync("Second", (_, _) =>
            Task.FromResult(new OperationOutcome(true, false, "Should not run")));
        Assert.False(secondOutcome.Succeeded);

        release.SetResult();
        var firstOutcome = await firstTask;
        Assert.True(firstOutcome.Succeeded);
        Assert.False(coordinator.IsRunning);
    }

    [Fact]
    public void FileRouting_ResolveUniqueTargetPath_BlocksTraversal()
    {
        var destDir = Path.Combine(_tempRoot, "safe-dest");
        Directory.CreateDirectory(destDir);

        var resolved = FileRoutingService.ResolveUniqueTargetPath(destDir, @"..\..\evil.txt", isDirectory: false);
        Assert.StartsWith(Path.GetFullPath(destDir), Path.GetFullPath(resolved), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("evil.txt", Path.GetFileName(resolved));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }
}
