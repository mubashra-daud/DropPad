namespace DropPad.Core.Models;

public sealed class HistoryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required ShelfItem Item { get; init; }
    public DateTimeOffset RemovedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class AppSettings
{
    public TransferMode TransferMode { get; set; } = TransferMode.Copy;
    public ThemePreference Theme { get; set; } = ThemePreference.Auto;
    public double BackdropOpacity { get; set; } = 0.88;
    public DockEdge DockEdge { get; set; } = DockEdge.Right;
    public bool AutoSummonOnDrag { get; set; } = true;
    public bool RequireShakeToSummon { get; set; } = false;
    public bool AutoHideAfterDrop { get; set; } = false;
    public bool LaunchAtLogin { get; set; } = false;
    public bool SoundEnabled { get; set; } = true;
    public bool ShowActionGrid { get; set; } = true;
    public bool SidebarExpanded { get; set; } = true;
    public double ShelfWidth { get; set; } = 384;
    public double ShelfHeight { get; set; } = 580;

    // Memory-only Clipboard History preferences (history itself is NEVER persisted to disk).
    public bool ClipboardHistoryEnabled { get; set; } = false;
    public int ClipboardExpiryMinutes { get; set; } = 60; // 5, 15, 60, 240, 1440

    // Optional Auto-Catch folder watchers
    public bool AutoCatchScreenshots { get; set; } = false;
    public bool AutoCatchDownloads { get; set; } = false;
}
