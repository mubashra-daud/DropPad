using DropShelf.Core.Models;
using DropShelf.Core.Services;
using Xunit;

namespace DropShelf.Core.Tests;

public sealed class ShelfStoreTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _stagingRoot;
    private readonly string _userRoot;
    private readonly StagingManager _staging;

    public ShelfStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dropshelf-store-{Guid.NewGuid():N}");
        _stagingRoot = Path.Combine(_tempRoot, "Staging");
        _userRoot = Path.Combine(_tempRoot, "UserFiles");
        Directory.CreateDirectory(_stagingRoot);
        Directory.CreateDirectory(_userRoot);
        _staging = new StagingManager(_stagingRoot);
    }

    [Fact]
    public void AddPaths_DeduplicatesCaseInsensitivelyAndIgnoresMissing()
    {
        var file = CreateUserFile("Report.pdf", "hello");
        var store = new ShelfStore(_staging);

        var added1 = store.AddPaths([file, Path.Combine(_userRoot, "missing.txt")]);
        var added2 = store.AddPaths([file.ToUpperInvariant()]);

        Assert.Single(added1);
        Assert.Empty(added2);
        Assert.Single(store.Items);
    }

    [Fact]
    public void ExternalFiles_AreNeverDeletedByHistoryClearOrEviction()
    {
        var userFile = CreateUserFile("photo.jpg", "important");
        var store = new ShelfStore(_staging);

        // Even if caller mistakenly passes StagedGenerated for a file outside staging, ShelfStore enforces ExternalOriginal.
        store.AddPaths([userFile], OwnershipKind.StagedGenerated);
        Assert.Equal(OwnershipKind.ExternalOriginal, store.Items[0].Ownership);

        store.ClearAll(recordInHistory: true);
        Assert.True(File.Exists(userFile));

        store.ClearHistory();
        Assert.True(File.Exists(userFile));
    }

    [Fact]
    public void StagedFiles_SurviveClearForHistoryRestore_ThenCleanupOnHistoryClear()
    {
        var jobDir = _staging.CreateJobDirectory("zip");
        var stagedZip = Path.Combine(jobDir, "archive.zip");
        File.WriteAllText(stagedZip, "zip-bytes");

        var store = new ShelfStore(_staging);
        store.AddPaths([stagedZip], OwnershipKind.StagedGenerated);

        // Clear keeps generated file alive because it is referenced by Recent Drops history.
        store.ClearAll(recordInHistory: true);
        Assert.Empty(store.Items);
        Assert.Single(store.History);
        Assert.True(File.Exists(stagedZip));

        // Restoring brings it back to shelf.
        var restore = store.RestoreFromHistory(store.History[0].Id);
        Assert.Equal(1, restore.RestoredCount);
        Assert.Single(store.Items);
        Assert.True(File.Exists(stagedZip));

        // Clearing again then clearing history removes the unreferenced staged file.
        store.ClearAll(recordInHistory: true);
        store.ClearHistory();
        Assert.False(File.Exists(stagedZip));
    }

    [Fact]
    public void StackAndSplit_PreservesMixedOwnershipAccurately()
    {
        var userFile = CreateUserFile("doc.txt", "original");
        var stagedFile = Path.Combine(_staging.CreateJobDirectory("img"), "compressed.png");
        File.WriteAllText(stagedFile, "png");

        var store = new ShelfStore(_staging);
        store.AddPaths([userFile], OwnershipKind.ExternalOriginal);
        store.AddPaths([stagedFile], OwnershipKind.StagedGenerated);

        Assert.True(store.StackAll());
        Assert.Single(store.Items);
        Assert.True(store.Items[0].IsStack);
        Assert.Equal(2, store.TotalLeafCount);

        var stackId = store.Items[0].Id;
        Assert.True(store.SplitStack(stackId));
        Assert.Equal(2, store.Items.Count);
        Assert.Equal(OwnershipKind.ExternalOriginal, store.Items.Single(i => i.FilePath == userFile).Ownership);
        Assert.Equal(OwnershipKind.StagedGenerated, store.Items.Single(i => i.FilePath == stagedFile).Ownership);

        // Clearing & clearing history deletes ONLY the staged file, never the user original.
        store.ClearAll(recordInHistory: true);
        store.ClearHistory();
        Assert.True(File.Exists(userFile));
        Assert.False(File.Exists(stagedFile));
    }

    [Fact]
    public void HistoryEviction_RemovesStagedFilesOnceEvictedBeyondLimit()
    {
        var store = new ShelfStore(_staging);
        var oldestStaged = Path.Combine(_staging.CreateJobDirectory("old"), "oldest.zip");
        File.WriteAllText(oldestStaged, "old");

        store.AddPaths([oldestStaged], OwnershipKind.StagedGenerated);
        store.ClearAll(recordInHistory: true);
        Assert.True(File.Exists(oldestStaged));

        for (int i = 0; i < ShelfStore.MaxHistoryEntries; i++)
        {
            var f = CreateUserFile($"file-{i}.txt", "x");
            store.AddPaths([f], OwnershipKind.ExternalOriginal);
            store.ClearAll(recordInHistory: true);
        }

        Assert.Equal(ShelfStore.MaxHistoryEntries, store.History.Count);
        Assert.False(File.Exists(oldestStaged));
    }

    private string CreateUserFile(string name, string content)
    {
        var path = Path.Combine(_userRoot, name);
        File.WriteAllText(path, content);
        return path;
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
