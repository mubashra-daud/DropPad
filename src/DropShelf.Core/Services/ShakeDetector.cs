namespace DropShelf.Core.Services;

/// <summary>
/// Pure, deterministic cursor shake detector for drag-and-shake summon.
/// Detects rapid back-and-forth directional reversals along X or Y axes while ignoring smooth curves.
/// </summary>
public sealed class ShakeDetector
{
    private readonly double _minSegmentPixels;
    private readonly double _minTotalTravelPixels;
    private readonly int _requiredReversals;
    private readonly long _windowMs;

    private readonly Queue<(double X, double Y, long TimeMs)> _samples = new();
    private double _lastX;
    private double _lastY;
    private bool _hasLast;

    private int _dirX;
    private double _accumX;
    private int _dirY;
    private double _accumY;

    private readonly Queue<long> _reversalTimestamps = new();

    public ShakeDetector(
        double minSegmentPixels = 22.0,
        double minTotalTravelPixels = 95.0,
        int requiredReversals = 3,
        long windowMs = 550)
    {
        _minSegmentPixels = minSegmentPixels;
        _minTotalTravelPixels = minTotalTravelPixels;
        _requiredReversals = requiredReversals;
        _windowMs = windowMs;
    }

    public void Reset()
    {
        _samples.Clear();
        _reversalTimestamps.Clear();
        _hasLast = false;
        _dirX = 0;
        _accumX = 0;
        _dirY = 0;
        _accumY = 0;
    }

    /// <summary>
    /// Feeds a new cursor sample (in screen pixels) and returns true when a deliberate shake gesture is recognized.
    /// </summary>
    public bool AddSample(double x, double y, long timestampMs)
    {
        _samples.Enqueue((x, y, timestampMs));
        while (_samples.Count > 0 && timestampMs - _samples.Peek().TimeMs > _windowMs)
        {
            _samples.Dequeue();
        }

        while (_reversalTimestamps.Count > 0 && timestampMs - _reversalTimestamps.Peek() > _windowMs)
        {
            _reversalTimestamps.Dequeue();
        }

        if (!_hasLast)
        {
            _lastX = x;
            _lastY = y;
            _hasLast = true;
            return false;
        }

        double dx = x - _lastX;
        double dy = y - _lastY;
        _lastX = x;
        _lastY = y;

        UpdateAxis(dx, ref _dirX, ref _accumX, timestampMs);
        UpdateAxis(dy, ref _dirY, ref _accumY, timestampMs);

        if (_reversalTimestamps.Count >= _requiredReversals && ComputeWindowTravel() >= _minTotalTravelPixels)
        {
            Reset();
            return true;
        }

        return false;
    }

    private void UpdateAxis(double delta, ref int currentDir, ref double accumulated, long timestampMs)
    {
        if (Math.Abs(delta) < 1.5)
        {
            return;
        }

        int stepDir = delta > 0 ? 1 : -1;

        if (currentDir == 0)
        {
            currentDir = stepDir;
            accumulated = Math.Abs(delta);
            return;
        }

        if (stepDir == currentDir)
        {
            accumulated += Math.Abs(delta);
        }
        else
        {
            if (accumulated >= _minSegmentPixels)
            {
                _reversalTimestamps.Enqueue(timestampMs);
            }

            currentDir = stepDir;
            accumulated = Math.Abs(delta);
        }
    }

    private double ComputeWindowTravel()
    {
        double total = 0;
        bool first = true;
        double prevX = 0, prevY = 0;

        foreach (var (x, y, _) in _samples)
        {
            if (!first)
            {
                double dx = x - prevX;
                double dy = y - prevY;
                total += Math.Sqrt(dx * dx + dy * dy);
            }

            prevX = x;
            prevY = y;
            first = false;
        }

        return total;
    }
}
