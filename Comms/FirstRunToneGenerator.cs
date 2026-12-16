using System;

namespace VoiceChatPlugin.VoiceChat;

/// <summary>
/// Pure managed chime generation for the first-run output test. Desktop calls this from a
/// ThreadPool worker, so this file must never depend on engine or IL2CPP-backed APIs.
/// </summary>
internal static class FirstRunToneGenerator
{
    internal const int FrameMilliseconds = 20;
    internal const int FrameCount = 30;
    internal const int SampleRate = 48_000;
    internal const int SampleFrames = FrameCount * SidecarProtocol.AudioOutFrames;

    internal static float[] CreateFrame(int frameIndex, float volume)
    {
        if ((uint)frameIndex >= FrameCount)
            throw new ArgumentOutOfRangeException(nameof(frameIndex));

        var samples = new float[SidecarProtocol.AudioOutSamples];
        Fill(samples, frameIndex * SidecarProtocol.AudioOutFrames, volume);
        return samples;
    }

    private static void Fill(Span<float> samples, int startFrame, float volume)
    {
        float master = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 2f) : 0f;
        for (int i = 0; i < samples.Length / 2; i++)
        {
            int n = startFrame + i;
            double t = n / (double)SampleRate;
            double progress = n / (double)(SampleFrames - 1);
            double envelope = Math.Sin(Math.PI * progress);
            envelope *= envelope;
            double chime = Math.Sin(2d * Math.PI * 523.25d * t) * 0.72d +
                           Math.Sin(2d * Math.PI * 659.25d * t) * 0.28d;
            float sample = Math.Clamp(
                (float)(chime * envelope * 0.16d * master), -0.7f, 0.7f);
            samples[i * 2] = sample;
            samples[i * 2 + 1] = sample;
        }
    }

#if ANDROID
    internal sealed class Playback
    {
        private readonly float[] _samples = new float[SampleFrames * 2];
        private int _position;

        internal Playback(float volume) => Fill(_samples, 0, volume);

        internal bool Complete => System.Threading.Volatile.Read(ref _position) == _samples.Length;

        internal void Read(Span<float> output)
        {
            int count = Math.Min(output.Length, _samples.Length - _position);
            _samples.AsSpan(_position, count).CopyTo(output);
            output[count..].Clear();
            System.Threading.Volatile.Write(ref _position, _position + count);
        }
    }
#endif
}
