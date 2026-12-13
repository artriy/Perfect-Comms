#if ANDROID
using System;
using System.Threading;
using VoiceChatPlugin.Audio;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class AndroidEchoCanceller
{
    private const int Frame = AudioHelpers.FrameSize;
    private const int MaxDelay = AudioHelpers.ClockRate / 2;
    private const int HistorySize = 65536;
    private const int Mask = HistorySize - 1;
    private const int Decimation = 6;
    private const int Taps = 96;
    private const int Lead = 12;
    private readonly float[] _history = new float[HistorySize];
    private readonly float[] _search = new float[(MaxDelay + Frame) / Decimation];
    private readonly float[] _aligned = new float[Frame + Taps - 1];
    private readonly float[] _weights = new float[Taps];
    private readonly float[] _prediction = new float[Frame];
    private long _written;
    private long _lastSound;
    private long _discardBefore;
    private float _candidateGain;
    private float _unexplainedPower;
    private long _next = -1;
    private int _misses;
    private int _searchCooldown;
    private bool _confirmed;

    internal void WritePlayback(ReadOnlySpan<float> stereo)
    {
        long end = _written;
        bool audible = false;
        for (int i = 1; i < stereo.Length; i += 2)
        {
            float mono = (stereo[i - 1] + stereo[i]) * 0.5f;
            mono = float.IsFinite(mono) ? Math.Clamp(mono, -1f, 1f) : 0f;
            _history[(int)end++ & Mask] = mono;
            audible |= MathF.Abs(mono) > 0.0005f;
        }
        if (audible) Volatile.Write(ref _lastSound, end);
        Volatile.Write(ref _written, end);
    }

    internal void Reset()
    {
        _discardBefore = Volatile.Read(ref _written);
        LoseAlignment();
    }

    private void LoseAlignment()
    {
        _next = -1;
        _confirmed = false;
        _misses = 0;
        _searchCooldown = 0;
    }

    internal void Cancel(Span<float> mic)
    {
        long end = Volatile.Read(ref _written);
        long earliest = Math.Max(_discardBefore, end - MaxDelay - Frame);
        if (end - earliest < Frame || Volatile.Read(ref _lastSound) <= earliest)
        {
            LoseAlignment();
            return;
        }

        float energy = 0f;
        foreach (float sample in mic) energy += sample * sample;
        long expected = _next;
        if (expected >= 0) _next += Frame;
        if (!float.IsFinite(energy) || energy < Frame * 1e-9f) return;

        long position = -1;
        float score = 0f;
        float gain = 0f;
        if (expected >= earliest && expected <= end - Frame + 2)
            position = Refine(mic, energy, expected, 2, earliest, end, out score, out gain);
        if (score < (_confirmed ? 0.08f : 0.30f))
        {
            if (_confirmed && ++_misses < 4) return;
            if (_searchCooldown > 0)
            {
                _searchCooldown--;
                return;
            }
            LoseAlignment();
            _searchCooldown = 4;
            long candidate = FindDelay(mic, earliest, end);
            if (candidate < 0) return;
            position = Refine(mic, energy, candidate, Decimation, earliest, end, out score, out gain);
            if (score < 0.36f) return;
            _candidateGain = gain;
            _next = position + Frame;
            return;
        }

        if (!_confirmed && gain / _candidateGain is < 0.5f or > 2f)
        {
            LoseAlignment();
            return;
        }
        _misses = 0;
        _next = position + Frame;
        if (!_confirmed || position != expected)
        {
            if (score < 0.30f) return;
            _confirmed = true;
            _unexplainedPower = 0.30f;
            Array.Clear(_weights);
            _weights[Taps - 1 - Lead] = gain;
        }

        long start = position - (Taps - 1 - Lead);
        for (int i = 0; i < _aligned.Length; i++)
        {
            long index = start + i;
            _aligned[i] = index >= _discardBefore && index < end ? _history[(int)index & Mask] : 0f;
        }
        if (Volatile.Read(ref _written) - start >= HistorySize)
        {
            Reset();
            return;
        }

        float predictedEnergy = 0f;
        float cross = 0f;
        for (int i = 0; i < Frame; i++)
        {
            float echo = 0f;
            for (int j = 0; j < Taps; j++) echo += _weights[j] * _aligned[i + j];
            _prediction[i] = echo;
            predictedEnergy += echo * echo;
            cross += echo * mic[i];
        }
        if (predictedEnergy < 1e-9f || cross < 0.6f * predictedEnergy || cross * cross < 0.06f * energy * predictedEnergy)
        {
            LoseAlignment();
            return;
        }

        float scale = Math.Min(1f, cross / predictedEnergy);
        float unexplained = Math.Max(0f, 1f - cross * cross / (energy * predictedEnergy));
        bool doubleTalk = unexplained > Math.Max(0.003f, 3f * _unexplainedPower);
        if (unexplained < 0.30f && !doubleTalk)
            TryImprovePrediction(mic);
        float trackingRate = unexplained < _unexplainedPower ? 0.25f : 0.004f;
        _unexplainedPower += trackingRate * (Math.Min(unexplained, 0.30f) - _unexplainedPower);
        for (int i = 0; i < Frame; i++) mic[i] -= scale * _prediction[i];
    }

    private void TryImprovePrediction(ReadOnlySpan<float> mic)
    {
        const int validationStart = Frame * 3 / 4;
        Span<float> candidate = stackalloc float[Taps];
        _weights.AsSpan().CopyTo(candidate);
        float power = 0f;
        for (int i = 0; i < Taps - 1; i++) power += _aligned[i] * _aligned[i];
        for (int i = 0; i < validationStart; i++)
        {
            float last = _aligned[i + Taps - 1];
            power = Math.Max(0f, power + last * last);
            float echo = 0f;
            for (int j = 0; j < Taps; j++) echo += candidate[j] * _aligned[i + j];
            float correction = 0.12f * (mic[i] - echo) / (power + 0.001f);
            for (int j = 0; j < Taps; j++) candidate[j] += correction * _aligned[i + j];
            power -= _aligned[i] * _aligned[i];
        }

        float currentError = 0f;
        float candidateError = 0f;
        for (int i = validationStart; i < Frame; i++)
        {
            float echo = 0f;
            for (int j = 0; j < Taps; j++) echo += candidate[j] * _aligned[i + j];
            float residual = mic[i] - _prediction[i];
            float trial = mic[i] - echo;
            currentError += residual * residual;
            candidateError += trial * trial;
        }
        if (candidateError < currentError) candidate.CopyTo(_weights);
    }

    private long FindDelay(ReadOnlySpan<float> mic, long earliest, long end)
    {
        Span<float> capture = stackalloc float[Frame / Decimation];
        float energy = 0f;
        for (int i = 0; i < capture.Length; i++)
        {
            float sum = 0f;
            for (int j = 0; j < Decimation; j++) sum += mic[i * Decimation + j];
            capture[i] = sum;
            energy += sum * sum;
        }
        int length = (int)(end - earliest) / Decimation;
        int index = (int)earliest;
        for (int i = 0; i < length; i++)
        {
            float sum = 0f;
            for (int j = 0; j < Decimation; j++) sum += _history[index++ & Mask];
            _search[i] = sum;
        }

        float power = 0f;
        for (int i = 0; i < capture.Length - 1; i++) power += _search[i] * _search[i];
        float best = 0.08f * energy;
        long position = -1;
        for (int offset = 0; offset <= length - capture.Length; offset++)
        {
            float last = _search[offset + capture.Length - 1];
            power += last * last;
            if (power > 1e-6f)
            {
                float cross = 0f;
                for (int i = 0; i < capture.Length; i++) cross += capture[i] * _search[offset + i];
                float score = cross * cross / power;
                if (score > best)
                {
                    best = score;
                    position = earliest + offset * Decimation;
                }
            }
            power -= _search[offset] * _search[offset];
        }
        return position;
    }

    private long Refine(ReadOnlySpan<float> mic, float energy, long center, int radius, long earliest, long end,
        out float score, out float gain)
    {
        score = 0f;
        gain = 0f;
        long best = -1;
        long limit = Math.Min(end - Frame, center + radius);
        for (long pos = Math.Max(earliest, center - radius); pos <= limit; pos++)
        {
            float cross = 0f;
            float power = 0f;
            for (int i = 0; i < Frame; i++)
            {
                float sample = _history[((int)pos + i) & Mask];
                cross += mic[i] * sample;
                power += sample * sample;
            }
            if (power < 1e-6f || MathF.Abs(cross) > 2f * power) continue;
            float match = cross * cross / (energy * power);
            if (match <= score) continue;
            score = match;
            gain = cross / power;
            best = pos;
        }
        return best;
    }
}
#endif
