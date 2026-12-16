#if ANDROID
using System;
using VoiceChatPlugin.Audio;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class AndroidVoicePlayback
{
    internal const int MaxInputFrames = 4096;
    private const int Rate = AudioHelpers.ClockRate;
    private readonly float[] _stereo = new float[MaxInputFrames * 2];
    private readonly AndroidMicrophoneMonitor _monitor;
    private readonly Action<float[], int>? _readVoice;
    private int _outputRate;
    private int _phase;
    private float _previousLeft, _previousRight, _left, _right;
    internal volatile AndroidEchoCanceller? EchoCanceller;

    internal AndroidVoicePlayback(AndroidMicrophoneMonitor monitor, Action<float[], int>? readVoice = null)
    {
        _monitor = monitor;
        _readVoice = readVoice;
    }

    internal void Render(Span<float> output, int channels, int outputRate)
    {
        if (channels <= 0 || outputRate <= 0 || output.Length % channels != 0)
        {
            output.Clear();
            return;
        }
        if (_outputRate != outputRate)
        {
            _outputRate = outputRate;
            _phase = 0;
            _previousLeft = _previousRight = _left = _right = 0;
        }

        int maxFrames = Math.Max(1, (int)((long)MaxInputFrames * outputRate / Rate));
        while (!output.IsEmpty)
        {
            int frames = Math.Min(output.Length / channels, maxFrames);
            int count = (int)((_phase + (long)frames * Rate) / outputRate) * 2;
            var stereo = _stereo.AsSpan(0, count);
            if (_readVoice == null) stereo.Clear();
            else _readVoice(_stereo, count);
            EchoCanceller?.WritePlayback(stereo);
            _monitor.MixInto(_stereo, count);

            var block = output[..(frames * channels)];
            if (outputRate == Rate && channels == 2)
                stereo.CopyTo(block);
            else
                ConvertOutput(block, channels);
            output = output[block.Length..];
        }
    }

    private void ConvertOutput(Span<float> output, int channels)
    {
        if (channels > 2) output.Clear();
        int input = 0;
        for (int i = 0; i < output.Length; i += channels)
        {
            _phase += Rate;
            while (_phase >= _outputRate)
            {
                _phase -= _outputRate;
                _previousLeft = _left;
                _previousRight = _right;
                _left = _stereo[input++];
                _right = _stereo[input++];
            }
            float fraction = (float)_phase / _outputRate;
            float left = _previousLeft + (_left - _previousLeft) * fraction;
            float right = _previousRight + (_right - _previousRight) * fraction;
            if (channels == 1)
                output[i] = (left + right) * 0.5f;
            else
            {
                output[i] = left;
                output[i + 1] = right;
            }
        }
    }
}
#endif
