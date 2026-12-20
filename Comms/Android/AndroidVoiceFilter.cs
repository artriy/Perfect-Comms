#if ANDROID
using System;
using VoiceChatPlugin.Audio;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class AndroidVoiceFilter
{
    private const int Frame = AudioHelpers.FrameSize;
    private readonly float[] _low = new float[Frame];
    private readonly float[] _mid = new float[Frame];
    private readonly float[] _high = new float[Frame];
    private Band _bass = new();
    private Band _voice = new();
    private Band _presence = new();
    private Band _air = new();
    private float _dc;
    private float _gain = 1f;
    private bool _suppressing;

    internal void Reset()
    {
        _dc = 0f;
        _gain = 1f;
        _bass = new();
        _voice = new();
        _presence = new();
        _air = new();
        _suppressing = false;
    }

    internal void Process(Span<float> mic, bool suppressNoise, bool stronger, bool automaticGain)
    {
        if (_suppressing && !suppressNoise) Reset();
        _suppressing = suppressNoise;
        if (!automaticGain) _gain = 1f;
        if (!suppressNoise && !automaticGain) return;

        float energy = 0f;
        for (int i = 0; i < mic.Length; i++)
        {
            float sample = float.IsFinite(mic[i]) ? mic[i] : 0f;
            if (suppressNoise)
            {
                sample -= _dc;
                _dc += 0.009f * sample;
            }
            mic[i] = sample;
            energy += sample * sample;
        }
        if (!float.IsNormal(_dc * _dc)) _dc = 0f;
        bool voiced = energy >= Frame * 0.000001f && HasPitch(mic);
        if (suppressNoise) Suppress(mic, stronger, voiced);
        if (automaticGain) LevelVoice(mic, voiced);
    }

    private static bool HasPitch(ReadOnlySpan<float> mic)
    {
        const int stride = 6;
        Span<float> envelope = stackalloc float[Frame / stride];
        for (int i = 0; i < envelope.Length; i++)
        {
            float sum = 0f;
            for (int j = 0; j < stride; j++) sum += mic[i * stride + j];
            envelope[i] = sum;
        }
        bool fallingEdge = false;
        for (int lag = 8; lag <= 100; lag++)
        {
            float cross = 0f;
            float energy = 0f;
            for (int i = lag; i < envelope.Length; i++)
            {
                float x = envelope[i];
                float y = envelope[i - lag];
                cross += x * y;
                energy += x * x + y * y;
            }
            if (cross < 0.1f * energy) fallingEdge = true;
            if (fallingEdge && lag >= 20 && cross > 0.30f * energy) return true;
        }
        return false;
    }

    private void Suppress(Span<float> mic, bool stronger, bool voiced)
    {
        for (int i = 0; i < mic.Length; i++)
        {
            float sample = mic[i];
            float low = _bass.LowPass(sample, 0.036f);
            float mid = _voice.LowPass(sample, 0.14f);
            float high = _presence.LowPass(sample, 0.40f);
            _low[i] = low;
            _mid[i] = mid - low;
            _high[i] = high - mid;
            mic[i] = sample - high;
        }
        _bass.Apply(_low, stronger, voiced);
        _voice.Apply(_mid, stronger, voiced);
        _presence.Apply(_high, stronger, voiced);
        _air.Apply(mic, stronger, voiced);
        for (int i = 0; i < mic.Length; i++) mic[i] += _low[i] + _mid[i] + _high[i];
    }

    private void LevelVoice(Span<float> mic, bool voiced)
    {
        float energy = 0f;
        float peak = 0f;
        foreach (float sample in mic)
        {
            energy += sample * sample;
            peak = Math.Max(peak, MathF.Abs(sample));
        }
        float rms = MathF.Sqrt(energy / Frame);
        float target = voiced && rms >= 0.004f ? Math.Clamp(0.07f / rms, 0.4f, 3f) : 1f;
        float speed = target < _gain ? 0.32f : 0.07f;
        float next = _gain + speed * (target - _gain);
        const float maxPeak = 0.90f;
        float ceiling = peak > 0.001f ? maxPeak / peak : 3f;
        next = Math.Min(next, ceiling);
        int ramp = Frame;
        if (_gain > ceiling)
        {
            ramp = 0;
            while (ramp < Frame && MathF.Abs(mic[ramp]) * _gain <= maxPeak) ramp++;
        }
        float step = (next - _gain) / Math.Max(ramp, 1);
        for (int i = 0; i < ramp; i++) mic[i] *= _gain + i * step;
        for (int i = ramp; i < Frame; i++) mic[i] *= next;
        _gain = next;
    }

    private struct Band()
    {
        private float _lowPass;
        private float _noise = 1e-7f;
        private float _gain = 1f;

        internal float LowPass(float sample, float coefficient)
            => _lowPass += coefficient * (sample - _lowPass);

        internal void Apply(Span<float> band, bool stronger, bool voiced)
        {
            if (!float.IsNormal(_lowPass * _lowPass)) _lowPass = 0f;
            float power = 0f;
            foreach (float sample in band) power += sample * sample;
            power /= Frame;
            if (power < _noise) _noise += 0.25f * (power - _noise);
            else if (!voiced)
                _noise += Math.Min(0.10f * (Math.Min(power, 0.0004f) - _noise), 0.22f * _noise + 1e-8f);

            float remaining = 1f - (stronger ? 1.65f : 1.15f) * _noise / Math.Max(power, 1e-10f);
            float target = MathF.Sqrt(Math.Max(stronger ? 0.0144f : 0.1024f, remaining));
            float next = target > _gain ? target : _gain + 0.35f * (target - _gain);
            int ramp = target > _gain ? Frame / 8 : Frame;
            float step = (next - _gain) / ramp;
            for (int i = 0; i < ramp; i++) band[i] *= _gain + i * step;
            for (int i = ramp; i < Frame; i++) band[i] *= next;
            _gain = next;
        }
    }
}
#endif
