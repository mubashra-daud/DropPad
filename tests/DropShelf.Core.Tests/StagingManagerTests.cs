using DropShelf.Core.Services;
using Xunit;

namespace DropShelf.Core.Tests;

public sealed class StagingManagerTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _stagingRoot;
    private readonly string _externalRoot;

    public StagingManagerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dropshelf-test-{Guid.NewGuid():N}");
        _stagingRoot = Path.Combine(_tempRoot, "Staging");
        _externalRoot = Path.Combine(_tempRoot, "StagingSibling");
        Directory.CreateDirectory(_stagingRoot);
        Directory.CreateDirectory(_externalRoot);
    }

    [Fact]
    public void IsInsideStaging_RejectsRootSiblingPrefixAndTraversal()
    {
        var manager = new StagingManager(_stagingRoot);
        var insideFile = Path.Combine(_stagingRoot, "job1", "out.zip");
        var siblingFile = Path.Combine(_externalRoot, "secret.txt");
        var traversalPath = Path.Combine(_stagingRoot, "..", "StagingSibling", "secret.txt");

        Assert.True(manager.IsInsideStaging(insideFile));
        Assert.False(manager.IsInsideStaging(_stagingRoot));
        Assert.False(manager.IsInsideStaging(siblingFile));
        Assert.False(manager.IsInsideStaging(traversalPath));
    }

    [Fact]
    public void CleanupUnreferenced_DeletesOnlyUnreferencedStagedFilesAndEmptyJobDirs()
    {
        var manager = new StagingManager(_stagingRoot);
        var job1 = manager.CreateJobDirectory("zip");
        var job2 = manager.CreateJobDirectory("img");

        var keptFile = Path.Combine(job1, "kept.zip");
        var orphanFile = Path.Combine(job2, "orphan.png");
        var externalFile = Path.Combine(_externalRoot, "user-doc.txt");

        File.WriteAllText(keptFile, "keep");
        File.WriteAllText(orphanFile, "remove");
        File.WriteAllText(externalFile, "untouched");

        int removed = manager.CleanupUnreferenced([keptFile]);

        Assert.Equal(1, removed);
        Assert.True(File.Exists(keptFile));
        Assert.False(File.Exists(orphanFile));
        Assert.False(Directory.Exists(job2));
        Assert.True(File.Exists(externalFile));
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
