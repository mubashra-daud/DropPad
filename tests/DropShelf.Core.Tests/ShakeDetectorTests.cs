using DropShelf.Core.Services;
using Xunit;

namespace DropShelf.Core.Tests;

public sealed class ShakeDetectorTests
{
    [Fact]
    public void StraightDrag_DoesNotTriggerShake()
    {
        var detector = new ShakeDetector();
        bool triggered = false;

        for (int i = 0; i < 20; i++)
        {
            triggered |= detector.AddSample(100 + i * 25, 200, i * 20);
        }

        Assert.False(triggered);
    }

    [Fact]
    public void RapidBackAndForthShake_TriggersSummon()
    {
        var detector = new ShakeDetector();
        bool triggered = false;

        // 4 rapid reversals with 45px strokes inside 350ms
        var samples = new (double x, double y, long t)[]
        {
            (100, 100, 0),
            (145, 100, 40),
            (95, 102, 90),
            (150, 98, 145),
            (95, 101, 200),
            (145, 100, 250),
        };

        foreach (var (x, y, t) in samples)
        {
            triggered |= detector.AddSample(x, y, t);
        }

        Assert.True(triggered);
    }

    [Fact]
    public void SlowWiggleOutsideTimeWindow_DoesNotTriggerShake()
    {
        var detector = new ShakeDetector(windowMs: 400);
        bool triggered = false;

        var samples = new (double x, double y, long t)[]
        {
            (100, 100, 0),
            (150, 100, 300),
            (100, 100, 650),
            (150, 100, 1000),
            (100, 100, 1350),
        };

        foreach (var (x, y, t) in samples)
        {
            triggered |= detector.AddSample(x, y, t);
        }

        Assert.False(triggered);
    }

    [Fact]
    public void MicroJitterBelowMinSegment_DoesNotTriggerShake()
    {
        var detector = new ShakeDetector(minSegmentPixels: 22.0);
        bool triggered = false;

        for (int i = 0; i < 16; i++)
        {
            double x = 100 + (i % 2 == 0 ? 5 : -5);
            triggered |= detector.AddSample(x, 100, i * 20);
        }

        Assert.False(triggered);
    }
}
