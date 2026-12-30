using DropShelf.Core.Services;
using DropShelf.Media;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace DropShelf.Media.Tests;

public sealed class BackgroundRemovalTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly StagingManager _staging;
    private readonly BackgroundModelStore _modelStore;

    public BackgroundRemovalTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dropshelf-bg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _staging = new StagingManager(Path.Combine(_tempRoot, "Staging"));
        _modelStore = new BackgroundModelStore(Path.Combine(_tempRoot, "Models"));
    }

    [Fact]
    public void PinnedModelSpecs_HaveValidHttpsUrlsSizesAndSha256()
    {
        foreach (var tier in new[] { BackgroundModelTier.Fast, BackgroundModelTier.Quality })
        {
            var spec = BackgroundModelStore.GetSpec(tier);
            Assert.StartsWith("https://huggingface.co/", spec.DownloadUrl);
            Assert.True(spec.ExpectedBytes > 10_000_000);
            Assert.Equal(64, spec.ExpectedSha256.Length);
            Assert.All(spec.ExpectedSha256, c => Assert.True(Uri.IsHexDigit(c)));
        }
    }

    [Fact]
    public async Task RemoveBackground_WhenModelNotInstalled_RefusesWithoutDownloading()
    {
        var imgPath = Path.Combine(_tempRoot, "subject.png");
        using (var img = new Image<Rgba32>(32, 32, Color.Red))
        {
            img.SaveAsPng(imgPath);
        }

        using var svc = new BackgroundRemovalService(_staging, _modelStore);
        var outcome = await svc.RemoveBackgroundAsync([imgPath], BackgroundModelTier.Fast);

        Assert.False(outcome.Succeeded);
        Assert.Contains("not installed", outcome.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.False(_modelStore.IsInstalled(BackgroundModelTier.Fast));
    }

    [Fact]
    public void ModelStore_CleanupAbandonedPartFiles_RemovesOnlyPartFiles()
    {
        Directory.CreateDirectory(_modelStore.ModelsDirectory);
        var partFile = Path.Combine(_modelStore.ModelsDirectory, "rmbg.onnx.abc.part");
        var keepFile = Path.Combine(_modelStore.ModelsDirectory, "readme.txt");
        File.WriteAllText(partFile, "partial");
        File.WriteAllText(keepFile, "keep");

        _modelStore.CleanupAbandonedPartFiles();

        Assert.False(File.Exists(partFile));
        Assert.True(File.Exists(keepFile));
    }

    [Fact]
    public void ApplySoftMaskToImage_UpscalesAndCompositesAlphaPreservingRgb()
    {
        using var img = new Image<Rgba32>(8, 8, new Rgba32(200, 100, 50, 255));

        // 2x2 mask: left column opaque (1.0), right column transparent (0.0)
        float[] mask = [1f, 0f, 1f, 0f];
        BackgroundRemovalService.ApplySoftMaskToImage(img, mask, 2, 2);

        // Far left should remain opaque with original RGB; far right should become transparent.
        Assert.Equal(200, img[0, 4].R);
        Assert.Equal(100, img[0, 4].G);
        Assert.Equal(50, img[0, 4].B);
        Assert.True(img[0, 4].A >= 240);
        Assert.True(img[7, 4].A <= 15);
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
