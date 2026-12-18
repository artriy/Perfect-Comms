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
    private readonly Action<float[], int, int, bool>? _readVoice;
    private readonly Func<long>? _getPlaybackVersion;
    private long _lastPlaybackVersion;
    private int _outputRate;
    private int _channels;
    private AndroidMicrophoneMonitor.Test? _lastTest;
    internal volatile int RouteRevision;
    private int _lastRoute;
    private int _phase;
    private float _previousLeft, _previousRight, _left, _right;
    internal volatile AndroidEchoCanceller? EchoCanceller;

    internal AndroidVoicePlayback(AndroidMicrophoneMonitor monitor)
    {
        _monitor = monitor;
    }

    internal AndroidVoicePlayback(AndroidMicrophoneMonitor monitor, Action<float[], int, int, bool> readVoice,
        Func<long> getPlaybackVersion) : this(monitor)
    {
        _readVoice = readVoice;
        _getPlaybackVersion = getPlaybackVersion;
    }

    private long PlaybackVersion => _getPlaybackVersion?.Invoke() ?? 0;

    internal void Render(Span<float> output, int channels, int outputRate, int drainMs = 300)
    {
        if (channels <= 0 || outputRate <= 0 || output.Length % channels != 0)
        {
            output.Clear();
            return;
        }
        var test = _monitor.Current;
        int route = RouteRevision;
        long version = PlaybackVersion;
        if (_outputRate != outputRate || _channels != channels || _lastTest != test ||
            _lastRoute != route || _lastPlaybackVersion != version)
        {
            _lastPlaybackVersion = version;
            _lastTest = test;
            _channels = channels;
            _lastRoute = route;
            _outputRate = outputRate;
            _phase = 0;
            _previousLeft = _previousRight = _left = _right = 0;
        }

        var rendered = output;
        int maxFrames = Math.Max(1, (int)((long)MaxInputFrames * outputRate / Rate));
        int framesLeft = output.Length / channels;
        int samplesLeft = (int)((_phase + (long)framesLeft * Rate) / outputRate) * 2;
        while (framesLeft > 0)
        {
            int frames = Math.Min(framesLeft, maxFrames);
            int count = frames == framesLeft ? samplesLeft : (int)((_phase + (long)frames * Rate) / outputRate) * 2;
            var stereo = _stereo.AsSpan(0, count);
            if (_readVoice == null) stereo.Clear();
            else _readVoice(_stereo, count, samplesLeft, output.Length == rendered.Length);
            EchoCanceller?.WritePlayback(stereo);
            test?.MixInto(stereo, Environment.TickCount64, drainMs);

            var block = output[..(frames * channels)];
            if (outputRate == Rate && channels == 2)
                stereo.CopyTo(block);
            else
                ConvertOutput(block, channels);
            output = output[block.Length..];
            framesLeft -= frames;
            samplesLeft -= count;
        }
        if (test != _monitor.Current || route != RouteRevision || version != PlaybackVersion) rendered.Clear();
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
