using DropShelf.Core.Models;
using DropShelf.Core.Services;
using Xunit;

namespace DropShelf.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _tempDir;

    public SettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"dropshelf-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAndClampsOpacity()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var store = new SettingsStore(path);

        store.Save(new AppSettings
        {
            TransferMode = TransferMode.Cut,
            Theme = ThemePreference.Light,
            DockEdge = DockEdge.Left,
            BackdropOpacity = 0.10, // below min 0.40
            RequireShakeToSummon = true
        });

        var loaded = store.Load();
        Assert.Equal(TransferMode.Cut, loaded.TransferMode);
        Assert.Equal(ThemePreference.Light, loaded.Theme);
        Assert.Equal(DockEdge.Left, loaded.DockEdge);
        Assert.Equal(0.20, loaded.BackdropOpacity);
        Assert.True(loaded.RequireShakeToSummon);
    }

    [Fact]
    public void Load_ReturnsDefaultsWhenFileIsCorrupt()
    {
        var path = Path.Combine(_tempDir, "bad.json");
        File.WriteAllText(path, "{ not valid json");

        var store = new SettingsStore(path);
        var loaded = store.Load();

        Assert.Equal(TransferMode.Copy, loaded.TransferMode);
        Assert.Equal(ThemePreference.Auto, loaded.Theme);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }
}
