using System.IO;
using System.Media;

namespace DropShelf.Platform.Windows;

public enum ShelfSoundCue
{
    Drop,
    Stack,
    Unstack,
    Clear
}

/// <summary>
/// Generates subtle, low-latency, soft-enveloped UI sound cues completely in memory (zero external audio files).
/// </summary>
public sealed class SoundFeedbackService
{
    private readonly Dictionary<ShelfSoundCue, byte[]> _wavCache = new();

    public bool Enabled { get; set; } = true;

    public SoundFeedbackService()
    {
        _wavCache[ShelfSoundCue.Drop] = SynthesizeChime(frequencyStartHz: 520, frequencyEndHz: 740, durationMs: 42, amplitude: 0.12);
        _wavCache[ShelfSoundCue.Stack] = SynthesizeChime(frequencyStartHz: 460, frequencyEndHz: 620, durationMs: 48, amplitude: 0.11);
        _wavCache[ShelfSoundCue.Unstack] = SynthesizeChime(frequencyStartHz: 620, frequencyEndHz: 460, durationMs: 48, amplitude: 0.11);
        _wavCache[ShelfSoundCue.Clear] = SynthesizeChime(frequencyStartHz: 420, frequencyEndHz: 290, durationMs: 55, amplitude: 0.10);
    }

    public void Play(ShelfSoundCue cue)
    {
        if (!Enabled || !_wavCache.TryGetValue(cue, out var wavBytes))
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                using var ms = new MemoryStream(wavBytes, writable: false);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch
            {
                // Audio device may be unavailable; fail silently.
            }
        });
    }

    private static byte[] SynthesizeChime(double frequencyStartHz, double frequencyEndHz, int durationMs, double amplitude)
    {
        const int sampleRate = 22050;
        const short bitsPerSample = 16;
        const short channels = 1;

        int sampleCount = (int)(sampleRate * (durationMs / 1000.0));
        int dataSize = sampleCount * channels * (bitsPerSample / 8);

        using var ms = new MemoryStream(44 + dataSize);
        using var writer = new BinaryWriter(ms);

        // RIFF WAVE header
        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16); // PCM chunk size
        writer.Write((short)1); // PCM format
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * (bitsPerSample / 8));
        writer.Write((short)(channels * (bitsPerSample / 8)));
        writer.Write(bitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataSize);

        double phase = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            double t = (double)i / Math.Max(1, sampleCount - 1);
            double freq = frequencyStartHz + (frequencyEndHz - frequencyStartHz) * t;
            phase += 2.0 * Math.PI * freq / sampleRate;

            // Smooth raised-cosine fade-in / exponential fade-out envelope (click-free).
            double attack = Math.Min(1.0, t / 0.12);
            double release = Math.Pow(1.0 - t, 1.6);
            double sample = Math.Sin(phase) * amplitude * attack * release;

            short pcm = (short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue);
            writer.Write(pcm);
        }

        return ms.ToArray();
    }
}
