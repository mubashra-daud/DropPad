using DropShelf.Core.Models;
using DropShelf.Core.Services;
using Xunit;

namespace DropShelf.Core.Tests;

public sealed class V2FeaturesTests
{
    [Fact]
    public void ClipboardStore_PreservesExactBytesWhitespaceAndLineEndings()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var store = new ClipboardStore(() => now);
        store.Configure(enabled: true, expiryMinutes: 60);

        const string exact = "  line1\twith\ttabs\r\nline2  \n";
        var res = store.CaptureText(exact);

        Assert.True(res.Captured);
        Assert.Single(store.Entries);
        Assert.Equal(exact, store.Entries[0].ExactText);
    }

    [Fact]
    public void ClipboardStore_PinProtectsFromEvictionButStillExpires_AndDisableClearsAll()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var store = new ClipboardStore(() => now);
        store.Configure(enabled: true, expiryMinutes: 5);

        store.CaptureText("pinned-secret-note");
        var pinnedId = store.Entries[0].Id;
        Assert.True(store.TogglePin(pinnedId));

        // Capture 60 more items — pinned item must survive capacity eviction past 50.
        for (int i = 0; i < 60; i++)
        {
            store.CaptureText($"item-{i}");
        }

        Assert.Equal(ClipboardStore.MaxEntries, store.Entries.Count);
        Assert.Contains(store.Entries, e => e.Id == pinnedId && e.IsPinned);

        // Advance clock past 5 minutes — even pinned entries expire!
        now = now.AddMinutes(6);
        int purged = store.PurgeExpired();
        Assert.True(purged > 0);
        Assert.Empty(store.Entries);

        // Disabling immediately wipes all entries.
        store.CaptureText("temp");
        Assert.Single(store.Entries);
        store.Configure(enabled: false, expiryMinutes: 60);
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void SmartContentParser_DetectsColorsUrlsAndTextSnippets()
    {
        var hex = SmartContentParser.ParseText("#3b82f6");
        Assert.NotNull(hex);
        Assert.Equal(ShelfItemKind.ColorSwatch, hex.Kind);
        Assert.Equal("#3B82F6", hex.ColorInfo!.Hex);
        Assert.Equal((59, 130, 246), (hex.ColorInfo.R, hex.ColorInfo.G, hex.ColorInfo.B));

        var rgb = SmartContentParser.ParseText("rgb(255, 87, 51)");
        Assert.NotNull(rgb);
        Assert.Equal(ShelfItemKind.ColorSwatch, rgb.Kind);
        Assert.Equal("#FF5733", rgb.ColorInfo!.Hex);

        var url = SmartContentParser.ParseText("https://www.github.com/hamidarslan/DropShelf-macOS");
        Assert.NotNull(url);
        Assert.Equal(ShelfItemKind.WebLink, url.Kind);
        Assert.Equal("github.com", url.DisplayName);

        var snippet = SmartContentParser.ParseText("var x = 42;\nConsole.WriteLine(x);");
        Assert.NotNull(snippet);
        Assert.Equal(ShelfItemKind.TextSnippet, snippet.Kind);
        Assert.Equal("var x = 42;\nConsole.WriteLine(x);", snippet.TextContent);
    }

    [Fact]
    public void CommandParser_ParsesCliFlagsStdinAndDropShelfUris()
    {
        var cli = CommandParser.ParseArguments(
            ["--theme", "dark", "--mode", "cut", "--stack", "file1.pdf"],
            pipedStdin: "#3B82F6");
        Assert.NotNull(cli);
        Assert.Equal(ThemePreference.Dark, cli.SetTheme);
        Assert.Equal(TransferMode.Cut, cli.SetMode);
        Assert.True(cli.Stack);
        Assert.Equal(["file1.pdf"], cli.AddPaths);
        Assert.Equal("#3B82F6", cli.AddText);

        var uriText = CommandParser.ParseUri("droppad://text?value=%23FF5733");
        Assert.NotNull(uriText);
        Assert.Equal("#FF5733", uriText.AddText);

        var uriClip = CommandParser.ParseUri("droppad://clipboard");
        Assert.NotNull(uriClip);
        Assert.True(uriClip.ToggleClipboard);

        // Legacy alias remains supported
        var legacyUri = CommandParser.ParseUri("dropshelf://toggle");
        Assert.NotNull(legacyUri);
        Assert.True(legacyUri.Toggle);
    }

    [Fact]
    public void PinnedItems_SurviveClearStackAndRestartIncludingStagedFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"DropShelfPinTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var staging = new StagingManager(Path.Combine(tempRoot, "Staging"));
            var pinnedStore = new PinnedItemsStore(Path.Combine(tempRoot, "Data"));
            var store = new ShelfStore(staging);

            var extFile = Path.Combine(tempRoot, "resume.pdf");
            File.WriteAllText(extFile, "pdf");
            var tempFile = Path.Combine(tempRoot, "temp.txt");
            File.WriteAllText(tempFile, "tmp");

            var jobDir = staging.CreateJobDirectory("snip");
            var stagedFile = Path.Combine(jobDir, "screenshot.png");
            File.WriteAllText(stagedFile, "png");

            store.AddPaths([tempFile, extFile]);
            store.AddPaths([stagedFile], OwnershipKind.StagedGenerated);
            var snippet = store.AddSmartText("Pinned note");
            Assert.NotNull(snippet);

            var extId = store.Items.First(i => i.FilePath == extFile).Id;
            var stagedId = store.Items.First(i => i.FilePath == stagedFile).Id;

            Assert.True(store.TogglePin(extId, pinnedStore.PrepareForPin));
            Assert.True(store.TogglePin(stagedId, pinnedStore.PrepareForPin));
            Assert.True(store.TogglePin(snippet!.Id, pinnedStore.PrepareForPin));
            pinnedStore.Save(store.GetPinnedItems());

            // Pinned items move to top and survive ClearAll.
            Assert.True(store.Items[0].IsPinned);
            Assert.True(store.Items[1].IsPinned);
            Assert.True(store.Items[2].IsPinned);

            int cleared = store.ClearAll();
            Assert.Equal(1, cleared);
            Assert.Equal(3, store.Items.Count);
            Assert.All(store.Items, i => Assert.True(i.IsPinned));

            // Simulate restart: purge staging and load pinned store into a fresh ShelfStore.
            staging.PurgeAll();
            Assert.False(File.Exists(stagedFile));

            var restoredStore = new ShelfStore(staging);
            restoredStore.LoadPinnedItems(pinnedStore.Load());
            Assert.Equal(3, restoredStore.Items.Count);
            Assert.All(restoredStore.Items, i => Assert.True(i.IsPinned));

            var restoredSnip = restoredStore.Items.First(i => i.DisplayName == "screenshot.png");
            Assert.True(File.Exists(restoredSnip.FilePath));

            // Unpinning and saving cleans up durable pinned copy.
            Assert.False(restoredStore.TogglePin(restoredSnip.Id));
            pinnedStore.Save(restoredStore.GetPinnedItems());
            Assert.False(File.Exists(restoredSnip.FilePath));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SettingsStore_PersistsAutoCatchFlags()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"DropShelfAutoCatchTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var settingsStore = new SettingsStore(Path.Combine(tempRoot, "settings.json"));
            var settings = new AppSettings
            {
                AutoCatchScreenshots = true,
                AutoCatchDownloads = true
            };
            settingsStore.Save(settings);

            var loaded = settingsStore.Load();
            Assert.True(loaded.AutoCatchScreenshots);
            Assert.True(loaded.AutoCatchDownloads);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
