#if ANDROID
using System;
using System.Threading;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class AndroidMicrophoneMonitor
{
    internal const int RecordingSamples = 48_000 * 3;
    internal const float MaximumGain = 0.5f;
    private volatile Test? _current;

    internal Test? Current => _current;
    internal bool Recording => _current?.Recording == true;

    internal Test Begin(float gain, bool replay = true)
    {
        Cancel();
        return _current = new Test(gain, replay);
    }

    internal void Cancel()
    {
        _current?.Cancel();
        _current = null;
    }

    internal sealed class Test
    {
        private const int Capture = 0, Stopping = 1, Replay = 2, Drain = 3, Complete = 4, Cancelled = 5;
        private readonly float[] _samples;
        private int _state;
        private int _written;
        private int _played;
        private long _drainUntil;
        private volatile float _gain;
        private string? _failure;

        internal Test(float gain, bool replay)
        {
            _samples = replay ? new float[RecordingSamples] : Array.Empty<float>();
            SetGain(gain);
        }

        internal bool MeterOnly => _samples.Length == 0;
        internal bool Recording => Volatile.Read(ref _state) == Capture;
        internal bool WaitingForCaptureStop => Volatile.Read(ref _state) == Stopping;
        internal bool Playing => Volatile.Read(ref _state) is Replay or Drain;
        internal bool Completed => Volatile.Read(ref _state) == Complete;
        internal bool Ended => Volatile.Read(ref _state) >= Complete;
        internal long DrainUntil => Volatile.Read(ref _drainUntil);
        internal string Status => Volatile.Read(ref _state) switch
        {
            Capture => MeterOnly ? "Listening - speak normally" : "Recording for 3 seconds...",
            Stopping => "Stopping microphone...",
            Replay or Drain => "Playing your recording...",
            Complete => "Microphone test complete",
            _ => _failure ?? "Microphone test stopped"
        };

        internal void SetGain(float gain)
            => _gain = float.IsFinite(gain) ? Math.Clamp(gain, 0f, MaximumGain) : MaximumGain;

        internal void Write(ReadOnlySpan<float> mono)
        {
            if (!Recording || MeterOnly) return;
            int count = Math.Min(mono.Length, RecordingSamples - _written);
            var destination = _samples.AsSpan(_written, count);
            mono[..count].CopyTo(destination);
            _written += count;
            if (!Recording) destination.Clear();
            else if (_written == RecordingSamples) Interlocked.CompareExchange(ref _state, Stopping, Capture);
        }

        internal void MixInto(Span<float> stereo, long now, int drainMs)
        {
            if (Volatile.Read(ref _state) != Replay) return;
            int frames = Math.Min(stereo.Length / 2, RecordingSamples - _played);
            if (frames == 0) return;
            Volatile.Write(ref _drainUntil, now + drainMs);
            float gain = _gain;
            for (int i = 0; i < frames; i++)
            {
                float sample = _samples[_played];
                _samples[_played++] = 0f;
                sample = float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) * gain : 0f;
                stereo[2 * i] = Math.Clamp(stereo[2 * i] + sample, -1f, 1f);
                stereo[2 * i + 1] = Math.Clamp(stereo[2 * i + 1] + sample, -1f, 1f);
            }
            if (_played == RecordingSamples) Interlocked.CompareExchange(ref _state, Drain, Replay);
        }

        internal void Tick(long now, bool captureReleased)
        {
            if (captureReleased && WaitingForCaptureStop)
                Interlocked.CompareExchange(ref _state, Replay, Stopping);
            if (Volatile.Read(ref _state) == Drain && now >= DrainUntil)
                Interlocked.CompareExchange(ref _state, Complete, Drain);
        }

        internal void Fail(string reason)
        {
            _failure = reason;
            Cancel();
        }

        internal void Cancel()
        {
            if (Ended) return;
            Interlocked.Exchange(ref _state, Cancelled);
            Array.Clear(_samples);
        }
    }
}
#endif
