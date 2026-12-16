#if ANDROID
using System;
using System.Threading;

namespace VoiceChatPlugin.VoiceChat;

/// <summary>
/// Lock-free local microphone monitor shared by Unity capture and Unity's realtime playback
/// callback. The delayed mode holds roughly one second of mono PCM before playback begins.
/// </summary>
internal sealed class AndroidMicrophoneMonitor
{
    private const int SampleRate = 48_000;
    private const int ImmediateLatencySamples = 3_840;
    private const int DelayedLatencySamples = SampleRate;
    private const int CapacitySamples = SampleRate * 2;
    private readonly float[] _monoScratch = new float[AndroidVoicePlayback.MaxInputFrames];
    private SpscFloatRing? _ring;
    private volatile float _gain = 1f;
    private int _enabled;
    private int _delayed;

    internal bool Enabled => Volatile.Read(ref _enabled) != 0;

    internal void Configure(bool enabled, bool delayed, float gain)
    {
        delayed &= enabled;
        float boundedGain = float.IsFinite(gain) ? Math.Clamp(gain, 0f, 2f) : 1f;
        if (enabled && Enabled &&
            Volatile.Read(ref _delayed) == (delayed ? 1 : 0) &&
            Volatile.Read(ref _ring) != null)
        {
            _gain = boundedGain;
            return;
        }

        Volatile.Write(ref _enabled, 0);
        _gain = boundedGain;
        if (!enabled)
        {
            Volatile.Write(ref _ring, null);
            Volatile.Write(ref _delayed, 0);
            return;
        }

        int latency = delayed ? DelayedLatencySamples : ImmediateLatencySamples;
        var ring = new SpscFloatRing(
            CapacitySamples,
            channels: 1,
            fadeFrames: 96,
            targetLatencySamples: latency,
            primeLatencySamples: latency,
            maximumLatencySamples: delayed ? SampleRate + SampleRate / 2 : 9_600,
            enableClockDriftCorrection: true);
        Volatile.Write(ref _ring, ring);
        Volatile.Write(ref _delayed, delayed ? 1 : 0);
        Volatile.Write(ref _enabled, 1);
    }

    internal void Write(float[] samples, int count)
    {
        if (!Enabled || samples == null || count <= 0) return;
        var ring = Volatile.Read(ref _ring);
        if (ring == null) return;
        count = Math.Min(count, samples.Length);
        ring.TryWrite(samples.AsSpan(0, count));
    }

    internal void MixInto(float[] interleavedStereo, int count)
    {
        if (!Enabled || interleavedStereo == null || count < 2) return;
        var ring = Volatile.Read(ref _ring);
        if (ring == null) return;
        int frames = Math.Min(count / 2, _monoScratch.Length);
        ring.Read(_monoScratch.AsSpan(0, frames));
        float gain = _gain;
        for (int frame = 0; frame < frames; frame++)
        {
            float sample = _monoScratch[frame] * gain;
            int index = frame * 2;
            interleavedStereo[index] = Math.Clamp(interleavedStereo[index] + sample, -1f, 1f);
            interleavedStereo[index + 1] = Math.Clamp(interleavedStereo[index + 1] + sample, -1f, 1f);
        }
    }
}

#endif
