using System.Text;

namespace DropShelf.Core.Services;

public sealed class ClipboardEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string ExactText { get; init; }
    public int ByteCount { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public bool IsPinned { get; set; }

    public string PreviewText
    {
        get
        {
            var collapsed = ExactText.Replace("\r\n", " ↵ ").Replace('\n', '↵').Replace('\t', ' ').Trim();
            if (string.IsNullOrEmpty(collapsed))
            {
                return $"({ExactText.Length} whitespace chars)";
            }

            return collapsed.Length > 96 ? collapsed[..96] + "…" : collapsed;
        }
    }
}

public sealed record ClipboardCaptureResult(bool Captured, string? Message = null);

/// <summary>
/// Strictly memory-only plain-text clipboard history.
/// Preserves exact bytes/whitespace/line endings, enforces 50-entry / 32 MiB single / 128 MiB total caps,
/// honors pin protection against capacity eviction while still expiring every entry on schedule,
/// and never writes clipboard payloads to disk.
/// </summary>
public sealed class ClipboardStore
{
    public const int MaxEntries = 50;
    public const long MaxSingleEntryBytes = 32L * 1024 * 1024;
    public const long MaxTotalRetainedBytes = 128L * 1024 * 1024;

    private readonly List<ClipboardEntry> _entries = new();
    private readonly Func<DateTimeOffset> _clock;

    public ClipboardStore(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsEnabled { get; private set; }
    public TimeSpan ExpiryDuration { get; private set; } = TimeSpan.FromHours(1);
    public IReadOnlyList<ClipboardEntry> Entries => _entries;
    public long TotalRetainedBytes => _entries.Sum(e => (long)e.ByteCount);

    public event EventHandler? Changed;

    public void Configure(bool enabled, int expiryMinutes)
    {
        var clampedMinutes = expiryMinutes switch
        {
            <= 5 => 5,
            <= 15 => 15,
            <= 60 => 60,
            <= 240 => 240,
            _ => 1440
        };

        bool wasEnabled = IsEnabled;
        IsEnabled = enabled;
        ExpiryDuration = TimeSpan.FromMinutes(clampedMinutes);

        if (!enabled)
        {
            // Disabling immediately clears all memory-only clipboard history.
            if (_entries.Count > 0 || wasEnabled)
            {
                _entries.Clear();
                Changed?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        // Update expiration horizon for existing entries when expiry preference changes.
        var now = _clock();
        foreach (var entry in _entries)
        {
            entry.ExpiresAtUtc = entry.CapturedAtUtc + ExpiryDuration;
        }

        PurgeExpired();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public ClipboardCaptureResult CaptureText(string? exactText)
    {
        if (!IsEnabled || string.IsNullOrEmpty(exactText))
        {
            return new ClipboardCaptureResult(false);
        }

        PurgeExpiredInternal();

        int bytes = Encoding.UTF8.GetByteCount(exactText);
        if (bytes > MaxSingleEntryBytes)
        {
            return new ClipboardCaptureResult(
                false,
                $"Clipboard entry exceeds 32 MiB limit ({ByteSizeFormatter.Format(bytes)}); not stored.");
        }

        var now = _clock();

        // Deduplicate exact match (case- and whitespace-sensitive!), preserving pin state and bumping to top.
        var existingIdx = _entries.FindIndex(e => string.Equals(e.ExactText, exactText, StringComparison.Ordinal));
        if (existingIdx >= 0)
        {
            var existing = _entries[existingIdx];
            _entries.RemoveAt(existingIdx);
            _entries.Insert(0, new ClipboardEntry
            {
                Id = existing.Id,
                ExactText = exactText,
                ByteCount = bytes,
                CapturedAtUtc = now,
                ExpiresAtUtc = now + ExpiryDuration,
                IsPinned = existing.IsPinned
            });
            Changed?.Invoke(this, EventArgs.Empty);
            return new ClipboardCaptureResult(true);
        }

        _entries.Insert(0, new ClipboardEntry
        {
            ExactText = exactText,
            ByteCount = bytes,
            CapturedAtUtc = now,
            ExpiresAtUtc = now + ExpiryDuration,
            IsPinned = false
        });

        EnforceCapacityLimits();
        Changed?.Invoke(this, EventArgs.Empty);
        return new ClipboardCaptureResult(true);
    }

    public bool TogglePin(Guid id)
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id);
        if (entry is null)
        {
            return false;
        }

        entry.IsPinned = !entry.IsPinned;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Remove(Guid id)
    {
        int removed = _entries.RemoveAll(e => e.Id == id);
        if (removed > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        return false;
    }

    public void ClearAll()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        _entries.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public int PurgeExpired()
    {
        int removed = PurgeExpiredInternal();
        if (removed > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    private int PurgeExpiredInternal()
    {
        var now = _clock();
        return _entries.RemoveAll(e => e.ExpiresAtUtc <= now);
    }

    private void EnforceCapacityLimits()
    {
        // Evict oldest unpinned entries first when exceeding count or memory ceiling.
        while (_entries.Count > MaxEntries || TotalRetainedBytes > MaxTotalRetainedBytes)
        {
            int victimIdx = _entries.FindLastIndex(e => !e.IsPinned);
            if (victimIdx < 0)
            {
                // All entries are pinned: evict oldest pinned entry only if strictly over total memory budget.
                if (TotalRetainedBytes > MaxTotalRetainedBytes && _entries.Count > 1)
                {
                    victimIdx = _entries.Count - 1;
                }
                else
                {
                    break;
                }
            }

            _entries.RemoveAt(victimIdx);
        }
    }
}
